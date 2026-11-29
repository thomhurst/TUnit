#if NET
using System.Globalization;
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
