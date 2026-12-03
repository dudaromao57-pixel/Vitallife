using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace VitalLife.Api;

// =====================================================================
// CONEXÃO COM O SQL SERVER (ADO.NET + Microsoft.Data.SqlClient)
// Todas as consultas usam PARÂMETROS (@nome), o que impede SQL Injection.
// =====================================================================
public sealed class Banco
{
    private readonly string _conexao;

    public Banco(IConfiguration config)
    {
        _conexao = config.GetConnectionString("VitalLife")
            ?? throw new InvalidOperationException("Connection string 'VitalLife' não encontrada no appsettings.json.");
    }

    public async Task<SqlConnection> AbrirAsync()
    {
        var con = new SqlConnection(_conexao);
        await con.OpenAsync();
        return con;
    }

    public static SqlCommand Comando(SqlConnection con, string sql, params (string Nome, object? Valor)[] parametros)
    {
        var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (nome, valor) in parametros)
            cmd.Parameters.AddWithValue(nome, valor ?? DBNull.Value);
        return cmd;
    }

    // Executa o script banco/VitalLife.sql (separando os lotes pelo comando GO)
    public async Task ExecutarScriptAsync(string caminho, ILogger log)
    {
        if (!File.Exists(caminho))
        {
            log.LogWarning("Script do banco não encontrado em {Caminho}. Execute o VitalLife.sql manualmente no SSMS.", caminho);
            return;
        }

        var conexaoMaster = new SqlConnectionStringBuilder(_conexao) { InitialCatalog = "master" }.ConnectionString;
        var texto = await File.ReadAllTextAsync(caminho);
        var lotes = Regex.Split(texto, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        await using var con = new SqlConnection(conexaoMaster);
        await con.OpenAsync();
        foreach (var lote in lotes)
        {
            var semComentarios = Regex.Replace(lote, @"/\*.*?\*/", "", RegexOptions.Singleline);
            semComentarios = Regex.Replace(semComentarios, @"--.*$", "", RegexOptions.Multiline);
            if (string.IsNullOrWhiteSpace(semComentarios)) continue;

            await using var cmd = con.CreateCommand();
            cmd.CommandText = lote;
            cmd.CommandTimeout = 120;
            await cmd.ExecuteNonQueryAsync();
        }
        log.LogInformation("Banco VitalLife pronto no SQL Server.");
    }
}

// =====================================================================
// CONSULTAS USADAS PELOS ENDPOINTS
// =====================================================================
public static class Repositorio
{
    private const string ColunasUsuario =
        "Id, Nome, Sobrenome, Email, Telefone, DataNascimento, Sexo, SenhaHash, SenhaSalt, " +
        "PalavraChaveHash, PalavraChaveSalt, DoisFatoresAtivo, DoisFatoresSegredo, DoisFatoresUltimoPasso";

    // "filtro" é sempre um texto fixo escrito no código (ex.: "Email = @v"); o valor vai como parâmetro
    public static async Task<UsuarioDb?> BuscarUsuarioAsync(Banco banco, string filtro, params (string, object?)[] parametros)
    {
        await using var con = await banco.AbrirAsync();
        await using var cmd = Banco.Comando(con, $"SELECT TOP (1) {ColunasUsuario} FROM dbo.Usuarios WHERE {filtro}", parametros);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;

        return new UsuarioDb(
            r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
            r.GetDateTime(5), r.GetString(6), r.GetString(7), r.GetString(8),
            r.IsDBNull(9) ? null : r.GetString(9),
            r.IsDBNull(10) ? null : r.GetString(10),
            r.GetBoolean(11),
            r.IsDBNull(12) ? null : r.GetString(12),
            r.IsDBNull(13) ? null : r.GetInt64(13));
    }

    public static async Task<int> ExecutarAsync(Banco banco, string sql, params (string, object?)[] parametros)
    {
        await using var con = await banco.AbrirAsync();
        await using var cmd = Banco.Comando(con, sql, parametros);
        return await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<bool> ExisteAsync(Banco banco, string sql, params (string, object?)[] parametros)
    {
        await using var con = await banco.AbrirAsync();
        await using var cmd = Banco.Comando(con, sql, parametros);
        return await cmd.ExecuteScalarAsync() is not null;
    }

    // ---------------- Bloqueio por tentativas de login ----------------

    public static async Task<int> MinutosBloqueadoAsync(Banco banco, string identificador)
    {
        await using var con = await banco.AbrirAsync();
        await using var cmd = Banco.Comando(con,
            @"SELECT DATEDIFF(SECOND, SYSUTCDATETIME(), BloqueadoAte)
                FROM dbo.TentativasLogin
               WHERE Identificador = @i AND BloqueadoAte > SYSUTCDATETIME()",
            ("@i", identificador));
        return await cmd.ExecuteScalarAsync() is int segundos ? (int)Math.Ceiling(segundos / 60.0) : 0;
    }

    // Soma uma falha; na 5ª bloqueia por 5 minutos. Retorna quantas tentativas ainda restam.
    public static async Task<int> RegistrarFalhaAsync(Banco banco, string identificador)
    {
        await using var con = await banco.AbrirAsync();
        await using var cmd = Banco.Comando(con,
            @"UPDATE dbo.TentativasLogin
                 SET Falhas = Falhas + 1, AtualizadoEm = SYSUTCDATETIME()
               WHERE Identificador = @i;
              IF @@ROWCOUNT = 0
                  INSERT INTO dbo.TentativasLogin (Identificador, Falhas) VALUES (@i, 1);

              UPDATE dbo.TentativasLogin
                 SET BloqueadoAte = DATEADD(MINUTE, 5, SYSUTCDATETIME()), Falhas = 0
               WHERE Identificador = @i AND Falhas >= 5;

              SELECT CASE WHEN BloqueadoAte > SYSUTCDATETIME() THEN 0 ELSE 5 - Falhas END
                FROM dbo.TentativasLogin
               WHERE Identificador = @i;",
            ("@i", identificador));
        return await cmd.ExecuteScalarAsync() is int restantes ? restantes : 0;
    }

    public static Task LimparFalhasAsync(Banco banco, string identificador) =>
        ExecutarAsync(banco, "DELETE FROM dbo.TentativasLogin WHERE Identificador = @i", ("@i", identificador));

    // ---------------- Log de segurança ----------------

    public static async Task LogAsync(Banco banco, string tipo, string? detalhe, string? ip)
    {
        try
        {
            if (detalhe is { Length: > 200 }) detalhe = detalhe[..200];
            await ExecutarAsync(banco,
                "INSERT INTO dbo.LogSeguranca (Tipo, Detalhe, Ip) VALUES (@t, @d, @ip)",
                ("@t", tipo), ("@d", detalhe), ("@ip", ip));
        }
        catch
        {
            // o log nunca deve derrubar a requisição
        }
    }
}

// =====================================================================
// SESSÕES (token enviado pelo site no cabeçalho "Authorization: Bearer ...")
// =====================================================================
public static class Sessoes
{
    public static async Task<string> CriarAsync(Banco banco, Guid usuarioId, string tipo, TimeSpan validade)
    {
        var token = Seguranca.NovoToken();
        await Repositorio.ExecutarAsync(banco,
            @"DELETE FROM dbo.Sessoes WHERE ExpiraEm < SYSUTCDATETIME();
              INSERT INTO dbo.Sessoes (TokenHash, UsuarioId, Tipo, ExpiraEm)
              VALUES (@h, @u, @t, DATEADD(SECOND, @s, SYSUTCDATETIME()));",
            ("@h", Seguranca.HashToken(token)), ("@u", usuarioId), ("@t", tipo), ("@s", (int)validade.TotalSeconds));
        return token;
    }

    public static async Task<Guid?> ValidarAsync(Banco banco, string? token, string tipo)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128) return null;
        await using var con = await banco.AbrirAsync();
        await using var cmd = Banco.Comando(con,
            "SELECT UsuarioId FROM dbo.Sessoes WHERE TokenHash = @h AND Tipo = @t AND ExpiraEm > SYSUTCDATETIME()",
            ("@h", Seguranca.HashToken(token)), ("@t", tipo));
        return await cmd.ExecuteScalarAsync() is Guid id ? id : null;
    }

    public static Task RemoverAsync(Banco banco, string token) =>
        Repositorio.ExecutarAsync(banco, "DELETE FROM dbo.Sessoes WHERE TokenHash = @h", ("@h", Seguranca.HashToken(token)));

    public static string? TokenDoCabecalho(HttpContext http)
    {
        var cabecalho = http.Request.Headers.Authorization.ToString();
        return cabecalho.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? cabecalho[7..].Trim() : null;
    }
}
