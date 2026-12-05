using AiMedical.Bot.Host.Routing;
using Xunit;

namespace AiMedical.UnitTests;

public sealed class BotNaturalIntentRouterTests
{
    [Theory]
    [InlineData("I want a beginner strength training plan")]
    [InlineData("Please log my workout from today")]
    [InlineData("Хочу составить план тренировок")]
    [InlineData("Запиши сегодняшнюю тренировку")]
    [InlineData("Chci sestavit tréninkový plán")]
    [InlineData("Zaznamenej dnešní cvičení")]
    public void IsTrainingRequest_RecognizesNaturalRequestsInSupportedLanguages(string text)
    {
        Assert.True(BotNaturalIntentRouter.IsTrainingRequest(text));
    }

    [Theory]
    [InlineData("I feel chest pain during exercise")]
    [InlineData("I have a question about my blood test")]
    [InlineData("У меня болит колено после бега")]
    [InlineData("Mám otázku k výsledkům krevního testu")]
    public void IsTrainingRequest_DoesNotRouteClinicalQuestionsByTopicAlone(string text)
    {
        Assert.False(BotNaturalIntentRouter.IsTrainingRequest(text));
    }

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
}
