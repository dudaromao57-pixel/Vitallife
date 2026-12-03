using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VitalLife.Api;

// =====================================================================
// SEGURANÇA: hash de senha, tokens de sessão e verificação em duas etapas
// =====================================================================
public static class Seguranca
{
    private const int Iteracoes = 600_000;   // PBKDF2-SHA256
    private const int TamanhoHash = 32;      // 256 bits
    private const int TamanhoSal = 16;       // 128 bits

    // Gera hash + sal aleatório (usado para senha e Palavra Chave)
    public static (string Hash, string Salt) GerarHash(string texto)
    {
        var sal = RandomNumberGenerator.GetBytes(TamanhoSal);
        return (Derivar(texto, sal), Convert.ToHexString(sal).ToLowerInvariant());
    }

    // Confere o texto digitado com o hash guardado, em tempo constante
    public static bool Verificar(string texto, string hashHex, string salHex)
    {
        try
        {
            var calculado = Convert.FromHexString(Derivar(texto, Convert.FromHexString(salHex.Trim())));
            var esperado = Convert.FromHexString(hashHex.Trim());
            return CryptographicOperations.FixedTimeEquals(calculado, esperado);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string Derivar(string texto, byte[] sal, int iteracoes = Iteracoes)
    {
        var bytes = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(texto), sal, iteracoes,
                                              HashAlgorithmName.SHA256, TamanhoHash);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    // Token de sessão: 256 bits aleatórios. No banco fica só o SHA-256 dele.
    public static string NovoToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    // ---------------- Verificação em duas etapas (TOTP, RFC 6238) ----------------

    // Retorna o "passo" de tempo do código (ou -1 se estiver errado).
    // Aceita até 90 segundos de diferença entre o relógio do celular e o do servidor.
    public static long PassoTotp(string segredoBase32, string codigoDigitado)
    {
        var codigo = new string((codigoDigitado ?? "").Where(char.IsDigit).ToArray());
        if (codigo.Length > 6) codigo = codigo[..6];
        if (codigo.Length != 6) return -1;

        var chave = DeBase32(segredoBase32);
        if (chave.Length == 0) return -1;

        var agora = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        foreach (var diferenca in new[] { 0, -1, 1, -2, 2, -3, 3 })
        {
            var passo = agora + diferenca;
            var esperado = Encoding.ASCII.GetBytes(CodigoTotp(chave, passo));
            if (CryptographicOperations.FixedTimeEquals(esperado, Encoding.ASCII.GetBytes(codigo)))
                return passo;
        }
        return -1;
    }

    public static bool SegredoValido(string? segredo) =>
        segredo is not null && Regex.IsMatch(segredo, "^[A-Z2-7]{16,64}$");

    private static string CodigoTotp(byte[] chave, long contador)
    {
        var mensagem = new byte[8];
        for (var i = 7; i >= 0; i--)
        {
            mensagem[i] = (byte)(contador & 0xFF);
            contador >>= 8;
        }

        using var hmac = new HMACSHA1(chave);
        var h = hmac.ComputeHash(mensagem);
        var o = h[^1] & 0x0F;
        var binario = ((h[o] & 0x7F) << 24) | (h[o + 1] << 16) | (h[o + 2] << 8) | h[o + 3];
        return (binario % 1_000_000).ToString("D6");
    }

    private static byte[] DeBase32(string texto)
    {
        const string alfabeto = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var saida = new List<byte>();
        int bits = 0, valor = 0;
        foreach (var c in texto.ToUpperInvariant())
        {
            var i = alfabeto.IndexOf(c);
            if (i < 0) continue;
            valor = (valor << 5) | i;
            bits += 5;
            if (bits >= 8)
            {
                saida.Add((byte)((valor >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }
        return saida.ToArray();
    }

    // ---------------- Firewall de conteúdo ----------------
    // Barra textos com cara de ataque (scripts, HTML perigoso). As consultas ao banco
    // já usam parâmetros, então SQL Injection não funciona de qualquer forma.
    private static readonly Regex PadraoSuspeito = new(
        @"<\s*/?\s*script|javascript\s*:|\bon[a-z]+\s*=|<\s*(iframe|object|embed|svg|img|link|meta|style|form|base)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool Suspeito(params string?[] valores) =>
        valores.Any(v => !string.IsNullOrEmpty(v) && PadraoSuspeito.IsMatch(v));
}
