using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.OpenTelemetry.Receiver;
using TUnit.OpenTelemetry.Tests.Helpers;

namespace TUnit.OpenTelemetry.Tests;

public class OtlpTraceParserTests
{
    [Test]
    public async Task Parse_SingleSpan_ExtractsIdsAndName()
    {
        await using var server = new OtlpTraceCaptureServer();
        server.Start();

        var sourceName = $"TUnit.Tests.Parser.{Guid.NewGuid():N}";
        var endpoint = $"http://127.0.0.1:{server.Port}/v1/traces";

        string expectedTraceId;
        string expectedSpanId;

        using (var source = new ActivitySource(sourceName))
        using (var provider = Sdk.CreateTracerProviderBuilder()
                   .AddSource(sourceName)
                   .SetResourceBuilder(ResourceBuilder.CreateDefault().AddService("parser-test-svc"))
                   .AddOtlpExporter(o =>
                   {
                       o.Endpoint = new Uri(endpoint);
                       o.Protocol = OtlpExportProtocol.HttpProtobuf;
                   })
                   .Build())
        {
            using var activity = source.StartActivity("parse-me", ActivityKind.Server);
            activity!.SetTag("probe.key", "probe-value");
            expectedTraceId = activity.TraceId.ToString();
            expectedSpanId = activity.SpanId.ToString();
        }

        var request = await server.WaitForRequestAsync("/v1/traces");

        var spans = OtlpTraceParser.Parse(request.Body);

        await Assert.That(spans).Count().IsEqualTo(1);

        var span = spans[0];
        // Parser emits lowercase to match Activity.TraceId/SpanId serialization.
        await Assert.That(span.TraceId).IsEqualTo(expectedTraceId);
        await Assert.That(span.SpanId).IsEqualTo(expectedSpanId);
        await Assert.That(span.Name).IsEqualTo("parse-me");
        await Assert.That(span.Kind).IsEqualTo(2); // SERVER
        await Assert.That(span.ResourceName).IsEqualTo("parser-test-svc");
        var probeAttr = span.Attributes.FirstOrDefault(kv => kv.Key == "probe.key");
        await Assert.That(probeAttr.Value).IsEqualTo("probe-value");
    }

    [Test]
    public async Task Parse_ParentChildSpans_LinksViaParentSpanId()
    {
        await using var server = new OtlpTraceCaptureServer();
        server.Start();

        var sourceName = $"TUnit.Tests.Parser.{Guid.NewGuid():N}";

        string parentSpanId;

        using (var source = new ActivitySource(sourceName))
        using (var provider = Sdk.CreateTracerProviderBuilder()
                   .AddSource(sourceName)
                   .AddOtlpExporter(o =>
                   {
                       o.Endpoint = new Uri($"http://127.0.0.1:{server.Port}/v1/traces");
                       o.Protocol = OtlpExportProtocol.HttpProtobuf;
                   })
                   .Build())
        {
            using var parent = source.StartActivity("parent")!;
            parentSpanId = parent.SpanId.ToString();
            using var child = source.StartActivity("child");
        }

        var request = await server.WaitForRequestAsync("/v1/traces");
        var spans = OtlpTraceParser.Parse(request.Body);

        var childSpan = spans.Single(s => s.Name == "child");
        await Assert.That(childSpan.ParentSpanId).IsEqualTo(parentSpanId);
    }

    [Test]
    public async Task Parse_ErrorStatus_ExtractsCodeAndMessage()
    {
        await using var server = new OtlpTraceCaptureServer();
        server.Start();

        var sourceName = $"TUnit.Tests.Parser.{Guid.NewGuid():N}";

        using (var source = new ActivitySource(sourceName))
        using (var provider = Sdk.CreateTracerProviderBuilder()
                   .AddSource(sourceName)
                   .AddOtlpExporter(o =>
                   {
                       o.Endpoint = new Uri($"http://127.0.0.1:{server.Port}/v1/traces");
                       o.Protocol = OtlpExportProtocol.HttpProtobuf;
                   })
                   .Build())
        {
            using var activity = source.StartActivity("failing")!;
            activity.SetStatus(ActivityStatusCode.Error, "oh no");
        }

        var request = await server.WaitForRequestAsync("/v1/traces");
        var spans = OtlpTraceParser.Parse(request.Body);

        var span = spans.Single();
        await Assert.That(span.StatusCode).IsEqualTo(2); // ERROR
        await Assert.That(span.StatusMessage).IsEqualTo("oh no");
    }

    [Test]
    public async Task Parse_ArrayAttributes_RenderedAsJsonArrays()
    {
        await using var server = new OtlpTraceCaptureServer();
        server.Start();

        var sourceName = $"TUnit.Tests.Parser.{Guid.NewGuid():N}";
        var endpoint = $"http://127.0.0.1:{server.Port}/v1/traces";

        using (var source = new ActivitySource(sourceName))
        using (var provider = Sdk.CreateTracerProviderBuilder()
                   .AddSource(sourceName)
                   .AddOtlpExporter(o =>
                   {
                       o.Endpoint = new Uri(endpoint);
                       o.Protocol = OtlpExportProtocol.HttpProtobuf;
                   })
                   .Build())
        {
            using var activity = source.StartActivity("chat", ActivityKind.Client);
            activity!.SetTag("gen_ai.response.finish_reasons", new[] { "stop", "say \"hi\"" });
            activity.SetTag("int.array", new long[] { 1, 2, 3 });
            activity.SetTag("bool.array", new[] { true, false });
        }

        var request = await server.WaitForRequestAsync("/v1/traces");
        var span = OtlpTraceParser.Parse(request.Body)[0];

        await Assert.That(span.Attributes.First(kv => kv.Key == "gen_ai.response.finish_reasons").Value)
            .IsEqualTo("[\"stop\",\"say \\\"hi\\\"\"]");
        await Assert.That(span.Attributes.First(kv => kv.Key == "int.array").Value).IsEqualTo("[1,2,3]");
        await Assert.That(span.Attributes.First(kv => kv.Key == "bool.array").Value).IsEqualTo("[true,false]");
    }

    [Test]
    public async Task Parse_DeeplyNestedArrays_DoesNotRecurseUnbounded()
    {
        // A payload nested far deeper than any instrumentation produces must parse without
        // exhausting the stack; levels past the cap collapse to null.
        var value = AnyValueString("leaf");
        for (var i = 0; i < 2_000; i++)
        {
            value = Field(5, Field(1, value)); // AnyValue{array_value=ArrayValue{values=[value]}}
        }

        var attribute = Concat(Field(1, Utf8("deep")), Field(2, value));
        var span = Concat(
            Field(1, new byte[16] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }),
            Field(2, new byte[8] { 1, 2, 3, 4, 5, 6, 7, 8 }),
            Field(5, Utf8("nested")),
            Field(9, attribute));
        var request = Field(1, Field(2, Field(2, span)));

        var spans = OtlpTraceParser.Parse(request);

        await Assert.That(spans).Count().IsEqualTo(1);
        var deep = spans[0].Attributes.First(kv => kv.Key == "deep").Value;
        await Assert.That(deep).StartsWith("[[[");
        await Assert.That(deep).Contains("null");
        await Assert.That(deep.Length).IsLessThan(100);
    }

    private static byte[] AnyValueString(string s) => Field(1, Utf8(s));

    private static byte[] Utf8(string s) => System.Text.Encoding.UTF8.GetBytes(s);

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    // Length-delimited protobuf field: tag (field << 3 | 2), varint length, payload.
    private static byte[] Field(int fieldNumber, byte[] payload)
    {
        var bytes = new List<byte>(payload.Length + 8);
        WriteVarint(bytes, (ulong)((fieldNumber << 3) | 2));
        WriteVarint(bytes, (ulong)payload.Length);
        bytes.AddRange(payload);
        return bytes.ToArray();
    }

    private static void WriteVarint(List<byte> bytes, ulong value)
    {
        while (value >= 0x80)
        {
            bytes.Add((byte)(value | 0x80));
            value >>= 7;
        }

        bytes.Add((byte)value);
    }

    [Test]
    public async Task Parse_Empty_ReturnsEmptyList()
    {
        var spans = OtlpTraceParser.Parse(Array.Empty<byte>());
        await Assert.That(spans).Count().IsEqualTo(0);
    }
}
