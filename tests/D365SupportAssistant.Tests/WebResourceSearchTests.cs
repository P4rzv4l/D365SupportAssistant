using D365Assistant.ViewModels;

namespace D365SupportAssistant.Tests;

public class WebResourceSearchTests
{
    [Theory]
    [InlineData("stk_", "stk%5B_%5D")]          // _ literal, não curinga
    [InlineData("50%", "50%5B%25%5D")]
    [InlineData("a[b", "a%5B%5B%5Db")]
    [InlineData("d'or", "d%27%27or")]
    public void Termo_vira_literal_no_contains(string termo, string esperado)
        => Assert.Equal(esperado, WebResourcesViewModel.ODataLikeLiteral(termo));
}
