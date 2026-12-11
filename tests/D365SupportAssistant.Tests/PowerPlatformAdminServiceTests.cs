using D365Assistant.Core.Services.Tools;
using System.Text.Json;

namespace D365SupportAssistant.Tests;

public class PowerPlatformAdminServiceTests
{
    private static JsonElement Props(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Status_de_conexao_ok_sem_statuses_ou_todos_connected()
    {
        Assert.Equal("Connected", PowerPlatformAdminService.ConnectionStatus(Props("""{"displayName":"x"}""")).Status);
        Assert.Equal("Connected", PowerPlatformAdminService.ConnectionStatus(Props("""{"statuses":[{"status":"Connected"}]}""")).Status);
    }

    [Fact]
    public void Status_de_conexao_com_erro_traz_a_mensagem()
    {
        var (status, error) = PowerPlatformAdminService.ConnectionStatus(Props(
            """{"statuses":[{"status":"Connected"},{"status":"Error","error":{"code":"Unauthenticated","message":"Token expirado"}}]}"""));
        Assert.Equal("Error", status);
        Assert.Equal("Token expirado", error);
    }
}
