#if NET
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using TUnit.Core;
using TUnit.Engine.Reporters.Html;

namespace TUnit.UnitTests;

public class HtmlReportSpanAttributeTests
{
    [Test]
    public async Task FormatTagValue_StringArray_IsJsonArray()
    {
        var result = ActivityCollector.FormatTagValue(new[] { "stop", "tool \"calls\"" });
        await Assert.That(result).IsEqualTo("[\"stop\",\"tool \\\"calls\\\"\"]");
    }

    [Test]
    public async Task FormatTagValue_IntArray_IsJsonArray()
    {
        var result = ActivityCollector.FormatTagValue(new[] { 1, 22, -3 });
        await Assert.That(result).IsEqualTo("[1,22,-3]");
    }

    [Test]
    public async Task FormatTagValue_BoolArray_IsLowercaseJson()
    {
        var result = ActivityCollector.FormatTagValue(new[] { true, false });
        await Assert.That(result).IsEqualTo("[true,false]");
    }

    [Test]
    public async Task FormatTagValue_Double_UsesInvariantCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            await Assert.That(ActivityCollector.FormatTagValue(0.25)).IsEqualTo("0.25");
            await Assert.That(ActivityCollector.FormatTagValue(new[] { 0.5, 1.25 })).IsEqualTo("[0.5,1.25]");
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Test]
    public async Task FormatTagValue_NonFiniteArrayElements_AreJsonNull()
    {
        await Assert.That(ActivityCollector.FormatTagValue(new[] { double.NaN, 1.5, double.PositiveInfinity }))
            .IsEqualTo("[null,1.5,null]");
        await Assert.That(ActivityCollector.FormatTagValue(new[] { float.NegativeInfinity }))
            .IsEqualTo("[null]");
    }

    [Test]
    public async Task FormatTagValue_SelfReferencingArray_Terminates()
    {
        var payload = new object[1];
        payload[0] = payload;

        var result = ActivityCollector.FormatTagValue(payload);

        await Assert.That(result).StartsWith("[[");
        await Assert.That(result).EndsWith("]]");
        await Assert.That(result).Contains("null");
    }

    [Test]
    public async Task FormatTagValue_NestingCap_MatchesOtlpReceiver()
    {
        // Eight array levels are kept; the ninth collapses to null (same limit as OtlpTraceParser).
        object value = "leaf";
        for (var i = 0; i < 9; i++)
        {
            value = new[] { value };
        }

        var result = ActivityCollector.FormatTagValue(value);

        await Assert.That(result).IsEqualTo(new string('[', 8) + "null" + new string(']', 8));
    }

    [Test]
    public async Task FormatTagValue_Scalars_Unchanged()
    {
        await Assert.That(ActivityCollector.FormatTagValue(null)).IsEqualTo("");
        await Assert.That(ActivityCollector.FormatTagValue("plain")).IsEqualTo("plain");
        await Assert.That(ActivityCollector.FormatTagValue(true)).IsEqualTo("true");
        await Assert.That(ActivityCollector.FormatTagValue(42L)).IsEqualTo("42");
    }

    [Test]
    public async Task MapSpanService_GenAiOperation_IsGenAi()
    {
        var span = MakeSpan("Experimental.Microsoft.Extensions.AI",
            new ReportKeyValue { Key = "server.address", Value = "api.openai.com" },
            new ReportKeyValue { Key = "gen_ai.operation.name", Value = "chat" });

        await Assert.That(HtmlReportGenerator.MapSpanService(span)).IsEqualTo("gen_ai");
    }

    [Test]
    public async Task MapSpanService_HttpSpan_Unchanged()
    {
        var span = MakeSpan("System.Net.Http",
            new ReportKeyValue { Key = "http.request.method", Value = "GET" });

        await Assert.That(HtmlReportGenerator.MapSpanService(span)).IsEqualTo("http.client");
    }

    [Test]
    public async Task GrowingHistory_StoresOnlyNewContent()
    {
        // Seeded tool results push history beyond gzip's window. Compare increments
        // to cancel out the fixed HTML template and allow for different gzip versions.
        var random = new Random(7881);
        var spans = new List<SpanData>();
        var messages = new List<string>();
        var sizes = new List<int>();
        for (var i = 1; i <= 40; i++)
        {
            var bytes = new byte[8192];
            random.NextBytes(bytes);
            messages.Add("{\"role\":\"tool\",\"content\":\"" + Convert.ToBase64String(bytes) + "\"}");
            var input = new ReportKeyValue { Key = "gen_ai.input.messages", Value = "[" + string.Join(",", messages) + "]" };
            spans.Add(MakeSpan("AI", input) with { SpanId = i.ToString(CultureInfo.InvariantCulture) });
            if (i is 10 or 20 or 40)
            {
                var html = GenerateReport(spans.ToArray());
                sizes.Add(html.Length);
            }
        }

        await Assert.That(sizes[2] - sizes[1]).IsLessThan(3 * (sizes[1] - sizes[0]));
    }

    [Test]
    public async Task InputHistory_RoundTripsAcrossSpansAndEvents()
    {
        const string key = "gen_ai.input.messages";
        const string first = """[{"role":"user","content":"😀"}]""";
        const string second = """[{"role":"user","content":"😁"}]""";
        var next = second.TrimEnd(']') + ",{\"role\":\"assistant\",\"content\":\"ok\"}]";
        var span = MakeSpan("AI", new ReportKeyValue { Key = key, Value = first }) with
        {
            Events = [new SpanEvent
            {
                Name = "gen_ai.client.inference.operation.details",
                Tags = [new ReportKeyValue { Key = key, Value = second }],
            }],
        };
        var html = GenerateReport([span, MakeSpan("AI", new ReportKeyValue { Key = key, Value = next }) with { SpanId = "2" }]);

        const string marker = """<script id="report-data" type="application/octet-stream">""";
        var start = html.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        using var stream = new MemoryStream(Convert.FromBase64String(html[start..end]));
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var data = await JsonDocument.ParseAsync(gzip);
        var spans = data.RootElement.GetProperty("tests")[0].GetProperty("spans");
        var literal = spans[0].GetProperty("attrs").GetProperty(key).GetString()!;
        var delta = spans[0].GetProperty("events")[0].GetProperty("attrs").GetProperty(key);
        var restored = literal[..delta[0].GetInt32()] + delta[1].GetString();
        var last = spans[1].GetProperty("attrs").GetProperty(key);

        await Assert.That(literal).IsEqualTo(first);
        await Assert.That(restored).IsEqualTo(second);
        await Assert.That(restored[..last[0].GetInt32()] + last[1].GetString()).IsEqualTo(next);
    }

    private static string GenerateReport(SpanData[] spans) => HtmlReportGenerator.GenerateHtml(new ReportData
    {
        AssemblyName = "AI", MachineName = "test", Timestamp = "2026-01-01T00:00:00Z",
        TUnitVersion = "1", OperatingSystem = "test", RuntimeVersion = "1",
        Summary = new ReportSummary { Total = 1, Passed = 1 },
        Groups = [new ReportTestGroup
        {
            ClassName = "Chat", Namespace = "Tests", Summary = new ReportSummary { Total = 1, Passed = 1 },
            Tests = [new ReportTestResult
            {
                Id = "1", DisplayName = "Chat", MethodName = "Chat", ClassName = "Chat",
                Status = "Passed", TraceId = spans[0].TraceId,
            }],
        }],
        Spans = spans,
    });

    private static SpanData MakeSpan(string source, params ReportKeyValue[] tags) => new()
    {
        TraceId = "0af7651916cd43dd8448eb211c80319c",
        SpanId = "b7ad6b7169203331",
        Name = "span",
        Source = source,
        Kind = "Client",
        Status = "Unset",
        Tags = tags,
    };
}
#endif
