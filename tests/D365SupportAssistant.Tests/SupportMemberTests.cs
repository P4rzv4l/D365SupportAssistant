using D365Assistant.Core.Models;

namespace D365SupportAssistant.Tests;

public class SupportMemberTests
{
    [Fact]
    public void Le_json_com_comentarios_e_corrige_valores_fora_da_faixa()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var path = Path.Combine(dir, "membros.json");
        File.WriteAllText(path, """
            // comentário no topo
            [
              { "nome": "Ana Lima", "foto": "fotos/ana.jpg", "raridade": 9, "paciencia": 150, "sla": -3 },
              { "nome": "", "cargo": "sem nome, ignorado" },
            ]
            """);

        var list = SupportMember.Load(path);

        var ana = Assert.Single(list);
        Assert.Equal("AL", ana.Initials);
        Assert.Equal(5, ana.Rarity);
        Assert.Equal("Lendária", ana.RarityName);
        Assert.Equal(100, ana.Patience);
        Assert.Equal(0, ana.Sla);
        Assert.Equal(Path.Combine(dir, "fotos/ana.jpg"), ana.Photo);
    }

    [Fact]
    public void Arquivo_ausente_devolve_lista_vazia()
        => Assert.Empty(SupportMember.Load(Path.Combine(Path.GetTempPath(), "nao-existe-" + Guid.NewGuid() + ".json")));

    [Fact]
    public void Json_do_repositorio_e_valido()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Suporte", "membros.json");
        Assert.NotEmpty(SupportMember.Load(path)); // quantidade muda conforme a equipe
    }
}
