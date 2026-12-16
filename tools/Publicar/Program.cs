// Publicar.exe: compila em Release, roda os testes e, se tudo passar, cria e envia
// a tag vX.Y.Z. A tag dispara o workflow .github/workflows/publish.yml, que gera o
// instalador (Velopack) e a Release no GitHub.
//
// Uso:  Publicar.exe                (sugere a próxima versão minor e pergunta)
//       Publicar.exe 1.7.0          (versão explícita)
//       Publicar.exe --simular      (faz tudo menos criar/enviar a tag)
using System.Diagnostics;
using System.Text.RegularExpressions;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var simular = args.Contains("--simular");
var versaoArg = args.FirstOrDefault(a => !a.StartsWith("--"));

try
{
    var raiz = AcharRaiz();
    Directory.SetCurrentDirectory(raiz);
    Passo($"Repositório: {raiz}");

    // 1. Repositório limpo e igual ao origin/master
    if (Git("rev-parse --abbrev-ref HEAD").Trim() != "master")
        Falha("Você não está no branch master.");
    var pendentes = Git("status --porcelain").Trim();
    if (pendentes.Length > 0)
        Falha("Há mudanças não commitadas. Faça commit (e push) antes de publicar:\n" + pendentes);
    Passo("Buscando novidades do GitHub");
    Git("fetch origin --tags");
    if (Git("rev-parse HEAD").Trim() != Git("rev-parse origin/master").Trim())
        Falha("Seu master está diferente do origin/master. Faça git pull / git push antes.");
    var commit = Git("rev-parse HEAD").Trim(); // a tag vai neste commit, mesmo que haja outro durante os testes
    Ok("master limpo e sincronizado");

    // 2. Versão
    var ultima = Git("tag --list v*.*.* --sort=-v:refname").Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(t => t.Trim()).FirstOrDefault() ?? "v0.0.0";
    var p = ultima.TrimStart('v').Split('.').Select(int.Parse).ToArray();
    var sugerida = $"{p[0]}.{p[1] + 1}.0";
    var versao = versaoArg;
    if (versao is null)
    {
        Console.Write($"\nÚltima versão: {ultima}. Nova versão [{sugerida}]: ");
        versao = Console.ReadLine()?.Trim();
        if (string.IsNullOrEmpty(versao)) versao = sugerida;
    }
    versao = versao.TrimStart('v');
    if (!Regex.IsMatch(versao, @"^\d+\.\d+\.\d+$")) Falha($"Versão inválida: {versao} (use X.Y.Z)");
    if (Git($"tag --list v{versao}").Trim().Length > 0) Falha($"A tag v{versao} já existe.");
    var nova = versao.Split('.').Select(int.Parse).ToArray();
    if (Comparar(nova, p) <= 0) Falha($"v{versao} não é maior que {ultima}.");

    // 3. Build e testes (qualquer erro para tudo)
    Passo("Compilando em Release");
    Rodar("dotnet", $"build D365SupportAssistant.csproj -c Release --nologo -p:Version={versao}");
    Ok("Build ok");
    Passo("Rodando os testes");
    Rodar("dotnet", "test tests/D365SupportAssistant.Tests/D365SupportAssistant.Tests.csproj -c Release --nologo");
    Ok("Todos os testes passaram");

    // 4. Tag e push
    if (simular)
    {
        Ok($"Simulação concluída: tudo pronto para publicar v{versao} (nenhuma tag criada).");
        return Fim(0);
    }
    Console.Write($"\nPublicar v{versao}? [s/N]: ");
    if (!string.Equals(Console.ReadLine()?.Trim(), "s", StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine("Cancelado.");
        return Fim(0);
    }
    Git($"tag -a v{versao} -m \"Versão {versao}\" {commit}");
    try { Rodar("git", $"push origin v{versao}"); }
    catch (FalhaException)
    {
        Git($"tag -d v{versao}"); // sem isto, a próxima tentativa diria que a tag já existe
        throw;
    }
    Ok($"Tag v{versao} enviada. O GitHub está gerando a Release (~5 min):");
    Console.WriteLine("  https://github.com/P4rzv4l/D365SupportAssistant/actions");
    return Fim(0);
}
catch (FalhaException)
{
    return Fim(1);
}

static string AcharRaiz()
{
    foreach (var inicio in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        for (var d = new DirectoryInfo(inicio); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "D365SupportAssistant.sln"))) return d.FullName;
    Falha("Não achei o D365SupportAssistant.sln. Rode o Publicar.exe de dentro do repositório.");
    return "";
}

static string Git(string argumentos)
{
    using var proc = Iniciar("git", argumentos, capturar: true);
    var erro = proc.StandardError.ReadToEndAsync(); // lê os dois canais juntos: um cheio travaria o git
    var saida = proc.StandardOutput.ReadToEnd();
    proc.WaitForExit();
    if (proc.ExitCode != 0) Falha($"git {argumentos} falhou:\n{erro.Result}");
    return saida;
}

static void Rodar(string exe, string argumentos)
{
    using var proc = Iniciar(exe, argumentos, capturar: false);
    proc.WaitForExit();
    if (proc.ExitCode != 0) Falha($"{exe} {argumentos.Split(' ')[0]} falhou (código {proc.ExitCode}). Nada foi publicado.");
}

static Process Iniciar(string exe, string argumentos, bool capturar)
{
    // stdin próprio: dotnet/git não podem consumir a resposta da confirmação.
    var proc = Process.Start(new ProcessStartInfo(exe, argumentos)
    { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = capturar, RedirectStandardError = capturar })!;
    proc.StandardInput.Close();
    return proc;
}

static int Comparar(int[] a, int[] b)
{
    for (var i = 0; i < 3; i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
    return 0;
}

static void Passo(string msg) { Console.ForegroundColor = ConsoleColor.Cyan; Console.WriteLine($"\n> {msg}"); Console.ResetColor(); }
static void Ok(string msg) { Console.ForegroundColor = ConsoleColor.Green; Console.WriteLine($"  OK {msg}"); Console.ResetColor(); }
static void Falha(string msg)
{
    Console.ForegroundColor = ConsoleColor.Red; Console.WriteLine($"\nERRO: {msg}"); Console.ResetColor();
    throw new FalhaException();
}

static int Fim(int codigo)
{
    // Aberto com duplo clique: segura a janela para dar tempo de ler.
    if (!Console.IsInputRedirected) { Console.Write("\nEnter para fechar..."); Console.ReadLine(); }
    return codigo;
}

class FalhaException : Exception { }
