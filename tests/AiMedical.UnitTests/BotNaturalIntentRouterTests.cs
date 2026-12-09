using AiMedical.Bot.Host.Routing;
using Xunit;

namespace AiMedical.UnitTests;

public sealed class BotNaturalIntentRouterTests
{
    [Theory]
    [InlineData("Show me a graph of my glucose", "glucose")]
    [InlineData("Покажи график динамики гемоглобина", "гемоглобина")]
    [InlineData("Zobraz graf vývoje HbA1c", "HbA1c")]
    [InlineData("/chart 2160-0", "2160-0")]
    public void TryGetChartQuery_ExtractsAnalyteFromNaturalRequest(string text, string expectedQuery)
    {
        Assert.True(BotNaturalIntentRouter.TryGetChartQuery(text, out string query));
        Assert.Contains(expectedQuery, query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryGetChartQuery_DoesNotRouteTrendAnalysisAsAChartRequest()
    {
        Assert.False(BotNaturalIntentRouter.TryGetChartQuery(
            "Оцени динамику моего креатинина по загруженным анализам крови.",
            out _));
    }

    [Theory]
    [InlineData("Stop")]
    [InlineData("Cancel that")]
    [InlineData("Отмени это")]
    [InlineData("Zruš to")]
    public void IsCancellation_RecognizesNaturalCancellation(string text)
    {
        Assert.True(BotNaturalIntentRouter.IsCancellation(text));
    }

    [Theory]
    [InlineData("Confirm")]
    [InlineData("Подтверждаю")]
    [InlineData("Potvrzuji")]
    public void IsExtractionConfirmation_RecognizesMultilingualConfirmations(string text)
    {
        Assert.True(BotNaturalIntentRouter.IsExtractionConfirmation(text));
    }

    [Theory]
    [InlineData("Discard")]
    [InlineData("Отклонить")]
    [InlineData("Zahodit")]
    public void IsExtractionRejection_RecognizesMultilingualRejections(string text)
    {
        Assert.True(BotNaturalIntentRouter.IsExtractionRejection(text));
    }
}
