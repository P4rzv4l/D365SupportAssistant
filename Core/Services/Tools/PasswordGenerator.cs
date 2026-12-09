// =============================================================================
//  PasswordGenerator.cs — Senha forte (port de gerador_senhas.py): ao menos
//  2 maiúsculas, 2 minúsculas, 2 números e 2 símbolos, com RNG criptográfico.
// =============================================================================

using System.Security.Cryptography;

namespace D365Assistant.Core.Services.Tools;

public static class PasswordGenerator
{
    private const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string Lower = "abcdefghijklmnopqrstuvwxyz";
    private const string Digits = "0123456789";
    private const string Symbols = "!@#$%&*()-_=+[]{}<>?";
    public const int MinLength = 8;

    public static string Generate(int length = 16)
    {
        if (length < MinLength)
            throw new ArgumentOutOfRangeException(nameof(length), $"Tamanho mínimo: {MinLength}.");

        var chars = new List<char>(length);
        foreach (var set in new[] { Upper, Lower, Digits, Symbols })
            for (var i = 0; i < 2; i++) chars.Add(Pick(set));
        const string all = Upper + Lower + Digits + Symbols;
        while (chars.Count < length) chars.Add(Pick(all));

        // Embaralha (Fisher-Yates) para os obrigatórios não ficarem no início.
        for (var i = chars.Count - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        return new string(chars.ToArray());
    }

    private static char Pick(string set) => set[RandomNumberGenerator.GetInt32(set.Length)];
}
