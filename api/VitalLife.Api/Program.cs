// =====================================================================
// VITAL LIFE — API EM C# (ASP.NET Core 8) + SQL SERVER
// ---------------------------------------------------------------------
// Esta API recebe os pedidos do site (index.html) e grava/lê os dados
// no banco SQL Server "VitalLife".
//
// Para rodar:  dotnet run   (dentro da pasta api/VitalLife.Api)
// Depois abra: http://localhost:5080
// =====================================================================

using System.Globalization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using VitalLife.Api;

var builder = WebApplication.CreateBuilder(args);

// Limite de tamanho das requisições (proteção contra envio de dados gigantes)
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 1_000_000);

builder.Services.AddSingleton<Banco>();
builder.Services.AddDataProtection().SetApplicationName("VitalLife");

// CORS: permite que o index.html aberto direto do computador (ou de outro endereço) chame a API
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(builder.Configuration.GetSection("VitalLife:OrigensPermitidas").Get<string[]>() ?? new[] { "http://localhost:5080" }).AllowAnyHeader().AllowAnyMethod()));

// FIREWALL / ANTI-DDoS DA APLICAÇÃO: limite de requisições por IP
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (contexto, cancelamento) =>
    {
        contexto.HttpContext.Response.ContentType = "application/json; charset=utf-8";
        await contexto.HttpContext.Response.WriteAsync(
            "{\"mensagem\":\"Muitas requisições em pouco tempo. Aguarde um minuto e tente novamente.\"}", cancelamento);
    };

    // Geral: até 120 requisições por minuto para cada IP
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "desconhecido",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    // Login, cadastro e recuperação de senha: até 10 por minuto para cada IP
    o.AddPolicy("autenticacao", http =>
        RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "desconhecido",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

var app = builder.Build();
var protetor = app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("VitalLife.TOTP.v1");

var config = app.Configuration.GetSection("VitalLife");
var horasSessao = config.GetValue("HorasSessao", 8);
var caminhoSite = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, config["CaminhoSite"] ?? "../../index.html"));

// Cria o banco e as tabelas no SQL Server ao iniciar (executa banco/VitalLife.sql)
if (config.GetValue("CriarBancoAutomaticamente", true))
{
    var caminhoScript = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, config["CaminhoScriptSql"] ?? "../../banco/VitalLife.sql"));
    try
    {
        await app.Services.GetRequiredService<Banco>().ExecutarScriptAsync(caminhoScript, app.Logger);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Não foi possível conectar ao SQL Server. Confira a connection string 'VitalLife' no appsettings.json.");
    }
}

// Cabeçalhos de segurança + permissão para sites https chamarem a API em localhost
app.Use(async (http, proximo) =>
{
    if (http.Request.Path.StartsWithSegments("/api")) http.Response.Headers["Cache-Control"] = "no-store";
    http.Response.Headers["X-Content-Type-Options"] = "nosniff";
    http.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    http.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await proximo();
});

app.UseCors();
app.UseRateLimiter();

// =====================================================================
// SITE: http://localhost:5080 abre o próprio index.html
// =====================================================================
app.MapGet("/", async () =>
    File.Exists(caminhoSite)
        ? Results.Content(await File.ReadAllTextAsync(caminhoSite), "text/html; charset=utf-8")
        : Results.Text($"index.html não encontrado em {caminhoSite}. Confira 'CaminhoSite' no appsettings.json."));

// =====================================================================
// SAÚDE: o site usa para saber se o SQL Server está conectado
// =====================================================================
foreach (var arquivo in new[] { "sw.js", "manifest.webmanifest", "icon-192.png", "icon-512.png" })
{
    var nome = arquivo;
    app.MapGet("/" + nome, () => Results.File(Path.Combine(Path.GetDirectoryName(caminhoSite)!, nome), nome.EndsWith(".png") ? "image/png" : nome.EndsWith(".js") ? "text/javascript" : "application/manifest+json"));
}
app.MapGet("/api/saude", async (Banco banco) =>
{
    try
    {
        await using var con = await banco.AbrirAsync();
        await using var cmd = Banco.Comando(con,
            "SELECT CAST(SERVERPROPERTY('ProductVersion') AS NVARCHAR(50)), CAST(SERVERPROPERTY('Edition') AS NVARCHAR(100)), DB_NAME()");
        await using var r = await cmd.ExecuteReaderAsync();
        await r.ReadAsync();
        return Results.Ok(new
        {
            status = "ok",
            api = "C# / ASP.NET Core",
            banco = "SQL Server",
            versao = r.GetString(0),
            edicao = r.GetString(1),
            database = r.GetString(2)
        });
    }
    catch (Exception ex)
    {
        return Results.Json(new { status = "erro", mensagem = "Sem conexão com o SQL Server: " + ex.Message }, statusCode: 503);
    }
});

// =====================================================================
// CADASTRO
// =====================================================================
app.MapPost("/api/usuarios", async (CadastroReq req, Banco banco, HttpContext http) =>
{
    var nome = (req.Nome ?? "").Trim();
    var sobrenome = (req.Sobrenome ?? "").Trim();
    var email = (req.Email ?? "").Trim().ToLowerInvariant();
    var telefone = SoDigitos(req.Telefone);
    var senha = req.Senha ?? "";
    var palavraChave = (req.PalavraChave ?? "").Trim();
    var sexo = (req.Sexo ?? "").Trim().ToUpperInvariant();

    if (nome.Length is 0 or > 60 || sobrenome.Length is 0 or > 60) return Erro(400, "Informe nome e sobrenome (até 60 caracteres).");
    if (email.Length > 120 || !EmailValido(email)) return Erro(400, "Informe um e-mail válido.");
    if (telefone.Length is < 10 or > 11) return Erro(400, "Informe um número de telefone válido com DDD.");
    if (senha.Length is < 15 or > 200) return Erro(400, "A senha deve ter pelo menos 15 caracteres.");
    if (palavraChave.Length > 60) return Erro(400, "A Palavra Chave pode ter no máximo 60 caracteres.");
    if (sexo is not ("M" or "F")) return Erro(400, "Informe o sexo.");
    if (!TentarData(req.DataNasc, out var nascimento) || nascimento.Year < 1900 || nascimento > DateTime.UtcNow)
        return Erro(400, "Informe uma data de nascimento válida.");
    if (Seguranca.Suspeito(nome, sobrenome, email, palavraChave))
        return Erro(400, "Os dados informados contêm caracteres não permitidos.");

    if (await Repositorio.ExisteAsync(banco, "SELECT 1 FROM dbo.Usuarios WHERE Email = @v", ("@v", email)))
        return Erro(409, "Este email já está cadastrado.");
    if (await Repositorio.ExisteAsync(banco, "SELECT 1 FROM dbo.Usuarios WHERE Telefone = @v", ("@v", telefone)))
        return Erro(409, "Este número de telefone já está cadastrado.");

    var (senhaHash, senhaSalt) = Seguranca.GerarHash(senha);
    string? pcHash = null, pcSalt = null;
    if (palavraChave.Length > 0) (pcHash, pcSalt) = Seguranca.GerarHash(palavraChave);

    var id = Guid.NewGuid();
    try
    {
        await Repositorio.ExecutarAsync(banco,
            @"INSERT INTO dbo.Usuarios
                (Id, Nome, Sobrenome, Email, Telefone, DataNascimento, Sexo, SenhaHash, SenhaSalt, PalavraChaveHash, PalavraChaveSalt)
              VALUES
                (@id, @nome, @sobrenome, @email, @telefone, @nascimento, @sexo, @senhaHash, @senhaSalt, @pcHash, @pcSalt)",
            ("@id", id), ("@nome", nome), ("@sobrenome", sobrenome), ("@email", email), ("@telefone", telefone),
            ("@nascimento", nascimento), ("@sexo", sexo), ("@senhaHash", senhaHash), ("@senhaSalt", senhaSalt),
            ("@pcHash", pcHash), ("@pcSalt", pcSalt));
    }
    catch (SqlException ex) when (ex.Number is 2627 or 2601)
    {
        return Erro(409, "E-mail ou telefone já cadastrado.");
    }

    var usuario = await Repositorio.BuscarUsuarioAsync(banco, "Id = @v", ("@v", id));
    var token = await Sessoes.CriarAsync(banco, id, "sessao", TimeSpan.FromHours(horasSessao));
    await Repositorio.LogAsync(banco, "cadastro", email, Ip(http));
    return Results.Json(new { token, usuario = usuario!.Publico() }, statusCode: 201);
}).RequireRateLimiting("autenticacao");

// =====================================================================
// LOGIN, VERIFICAÇÃO EM DUAS ETAPAS, RECUPERAÇÃO DE SENHA E SAIR
// =====================================================================
var auth = app.MapGroup("/api/auth").RequireRateLimiting("autenticacao");

auth.MapPost("/login", async (LoginReq req, Banco banco, HttpContext http) =>
{
    var identificador = (req.Identificador ?? "").Trim();
    var senha = req.Senha ?? "";
    if (identificador.Length is 0 or > 120 || senha.Length is 0 or > 200)
        return Erro(400, "Informe seu e-mail ou telefone e a senha.");

    // Aceita e-mail OU telefone
    var ehEmail = identificador.Contains('@');
    var chave = ehEmail ? identificador.ToLowerInvariant() : SoDigitos(identificador);

    var minutos = await Repositorio.MinutosBloqueadoAsync(banco, chave);
    if (minutos > 0)
        return Erro(423, $"Acesso temporariamente bloqueado por excesso de tentativas. Tente novamente em {minutos} minuto(s).");

    var usuario = ehEmail
        ? await Repositorio.BuscarUsuarioAsync(banco, "Email = @v", ("@v", chave))
        : await Repositorio.BuscarUsuarioAsync(banco, "Telefone = @v", ("@v", chave));

    bool senhaOk;
    if (usuario is null)
    {
        Seguranca.GerarHash(senha); // gasta o mesmo tempo, para não revelar quais e-mails existem
        senhaOk = false;
    }
    else
    {
        senhaOk = Seguranca.Verificar(senha, usuario.SenhaHash, usuario.SenhaSalt);
    }

    if (usuario is null || !senhaOk)
    {
        var restantes = await Repositorio.RegistrarFalhaAsync(banco, chave);
        await Repositorio.LogAsync(banco, restantes > 0 ? "login_incorreto" : "conta_bloqueada", chave, Ip(http));
        return Erro(401, restantes > 0
            ? $"E-mail/telefone ou senha incorretos. {restantes} tentativa(s) restante(s) antes do bloqueio temporário."
            : "Acesso bloqueado por 5 minutos após várias tentativas incorretas.");
    }

    await Repositorio.LimparFalhasAsync(banco, chave);

    if (usuario.DoisFatoresAtivo)
    {
        var temporario = await Sessoes.CriarAsync(banco, usuario.Id, "2fa", TimeSpan.FromMinutes(5));
        return Results.Ok(new { precisa2FA = true, tokenTemporario = temporario });
    }

    var token = await Sessoes.CriarAsync(banco, usuario.Id, "sessao", TimeSpan.FromHours(horasSessao));
    await Repositorio.LogAsync(banco, "login", usuario.Email, Ip(http));
    return Results.Ok(new { token, usuario = usuario.Publico() });
});

auth.MapPost("/2fa", async (DoisFatoresReq req, Banco banco, HttpContext http) =>
{
    var usuarioId = await Sessoes.ValidarAsync(banco, req.TokenTemporario, "2fa");
    if (usuarioId is null) return Erro(401, "O tempo para digitar o código acabou. Entre novamente.");

    var usuario = await Repositorio.BuscarUsuarioAsync(banco, "Id = @v", ("@v", usuarioId.Value));
    if (usuario is null || !usuario.DoisFatoresAtivo || usuario.DoisFatoresSegredo is null)
        return Erro(401, "Entre novamente.");

    var passo = Seguranca.PassoTotp(LerSegredo(usuario.DoisFatoresSegredo), req.Codigo ?? "");
    if (passo >= 0 && passo <= (usuario.DoisFatoresUltimoPasso ?? 0))
        return Erro(409, "Este código já foi usado. Aguarde o aplicativo mostrar um código novo (até 30 segundos) e digite o novo código.");

    if (passo < 0)
    {
        var restantes = await Repositorio.RegistrarFalhaAsync(banco, usuario.Email);
        if (restantes <= 0)
        {
            await Sessoes.RemoverAsync(banco, req.TokenTemporario!);
            await Repositorio.LogAsync(banco, "conta_bloqueada_2fa", usuario.Email, Ip(http));
            return Erro(423, "Muitas tentativas incorretas. Tente novamente em 5 minutos.");
        }
        return Erro(401, "Código incorreto. Confira se está usando a conta \"Vital Life\" no aplicativo e se a data e a hora do celular estão no automático. " +
                         $"{restantes} tentativa(s) restante(s).");
    }

    var aceito = await Repositorio.ExecutarAsync(banco, "UPDATE dbo.Usuarios SET DoisFatoresUltimoPasso = @p WHERE Id = @id AND (DoisFatoresUltimoPasso IS NULL OR DoisFatoresUltimoPasso < @p)",
        ("@p", passo), ("@id", usuario.Id));
    if (aceito == 0) return Erro(409, "Código já utilizado.");
    await Sessoes.RemoverAsync(banco, req.TokenTemporario!);
    await Repositorio.LimparFalhasAsync(banco, usuario.Email);

    var token = await Sessoes.CriarAsync(banco, usuario.Id, "sessao", TimeSpan.FromHours(horasSessao));
    await Repositorio.LogAsync(banco, "login_2fa", usuario.Email, Ip(http));
    return Results.Ok(new { token, usuario = usuario.Publico() });
});

auth.MapPost("/recuperar", () => Erro(503, "Recuperação indisponível até configurar verificação de identidade segura."));
auth.MapPost("/redefinir", () => Erro(503, "Recuperação indisponível."));

auth.MapPost("/sair", async (Banco banco, HttpContext http) =>
{
    var token = Sessoes.TokenDoCabecalho(http);
    if (token is not null) await Sessoes.RemoverAsync(banco, token);
    return Results.Ok(new { ok = true });
});

// =====================================================================
// DADOS DO USUÁRIO LOGADO (/api/me/...) — exigem o token de sessão
// =====================================================================
var me = app.MapGroup("/api/me").AddEndpointFilter(async (contexto, proximo) =>
{
    var http = contexto.HttpContext;
    var banco = http.RequestServices.GetRequiredService<Banco>();
    var usuarioId = await Sessoes.ValidarAsync(banco, Sessoes.TokenDoCabecalho(http), "sessao");
    if (usuarioId is null) return Erro(401, "Sessão expirada. Entre novamente.");
    http.Items["uid"] = usuarioId.Value;
    return await proximo(contexto);
});

// Tudo de uma vez, logo depois do login
me.MapGet("/dados", async (HttpContext http, Banco banco, string? data) =>
{
    var uid = Uid(http);
    var usuario = await Repositorio.BuscarUsuarioAsync(banco, "Id = @v", ("@v", uid));
    if (usuario is null) return Erro(401, "Sessão expirada. Entre novamente.");
    var hoje = DataOuHoje(data);

    await using var con = await banco.AbrirAsync();

    object? perfil = null;
    await using (var cmd = Banco.Comando(con, "SELECT PesoKg, AlturaCm, Fumante FROM dbo.Perfis WHERE UsuarioId = @u", ("@u", uid)))
    await using (var r = await cmd.ExecuteReaderAsync())
    {
        if (await r.ReadAsync())
            perfil = new { peso = r.GetDecimal(0), altura = r.GetDecimal(1), fumante = r.GetBoolean(2) };
    }

    object? rotina = null;
    await using (var cmd = Banco.Comando(con,
        "SELECT AguaLitros, HorasSono, Humor FROM dbo.RegistrosDiarios WHERE UsuarioId = @u AND Data = @d",
        ("@u", uid), ("@d", hoje)))
    await using (var r = await cmd.ExecuteReaderAsync())
    {
        if (await r.ReadAsync())
            rotina = new
            {
                aguaLitros = r.IsDBNull(0) ? (decimal?)null : r.GetDecimal(0),
                horasSono = r.IsDBNull(1) ? (decimal?)null : r.GetDecimal(1),
                humorDia = r.IsDBNull(2) ? null : r.GetString(2),
                dia = hoje.ToString("yyyy-MM-dd")
            };
    }

    var lembretes = new List<object>();
    await using (var cmd = Banco.Comando(con,
        "SELECT Id, NomeExame, DataSugerida, Status FROM dbo.Lembretes WHERE UsuarioId = @u ORDER BY DataSugerida, CriadoEm",
        ("@u", uid)))
    await using (var r = await cmd.ExecuteReaderAsync())
    {
        while (await r.ReadAsync())
            lembretes.Add(new { id = r.GetGuid(0), nomeExame = r.GetString(1), dataSugerida = r.GetDateTime(2).ToString("yyyy-MM-dd"), status = r.GetString(3) });
    }

    var triagens = new List<JsonElement>();
    await using (var cmd = Banco.Comando(con,
        "SELECT ResultadoJson FROM dbo.Triagens WHERE UsuarioId = @u ORDER BY CriadoEm",
        ("@u", uid)))
    await using (var r = await cmd.ExecuteReaderAsync())
    {
        while (await r.ReadAsync())
        {
            using var doc = JsonDocument.Parse(r.GetString(0));
            triagens.Add(doc.RootElement.Clone());
        }
    }

    return Results.Ok(new { usuario = usuario.Publico(), perfil, rotina, lembretes, triagens });
});

me.MapPut("/perfil", async (PerfilReq req, HttpContext http, Banco banco) =>
{
    if (req.Peso is not decimal peso || peso < 20m || peso > 400m ||
        req.Altura is not decimal altura || altura < 50m || altura > 260m)
        return Erro(400, "Peso ou altura inválidos.");

    await Repositorio.ExecutarAsync(banco,
        @"UPDATE dbo.Perfis SET PesoKg = @p, AlturaCm = @a, Fumante = @f, AtualizadoEm = SYSUTCDATETIME() WHERE UsuarioId = @u;
          IF @@ROWCOUNT = 0
              INSERT INTO dbo.Perfis (UsuarioId, PesoKg, AlturaCm, Fumante) VALUES (@u, @p, @a, @f);",
        ("@p", peso), ("@a", altura), ("@f", req.Fumante ?? false), ("@u", Uid(http)));
    return Results.Ok(new { ok = true });
});

// Água, sono e humor do dia — usa a STORED PROCEDURE dbo.sp_SalvarRegistroDiario
me.MapPut("/rotina", async (RotinaReq req, HttpContext http, Banco banco) =>
{
    if (req.AguaLitros is < 0m or > 20m || req.HorasSono is < 0m or > 24m)
        return Erro(400, "Valores de água ou sono inválidos.");
    var humor = string.IsNullOrWhiteSpace(req.HumorDia) ? null : req.HumorDia.Trim();
    if (humor is { Length: > 20 }) return Erro(400, "Humor inválido.");

    await using var con = await banco.AbrirAsync();
    await using var cmd = Banco.Comando(con, "dbo.sp_SalvarRegistroDiario",
        ("@UsuarioId", Uid(http)), ("@Data", DataOuHoje(req.Data)),
        ("@AguaLitros", req.AguaLitros), ("@HorasSono", req.HorasSono), ("@Humor", humor));
    cmd.CommandType = System.Data.CommandType.StoredProcedure;
    await cmd.ExecuteNonQueryAsync();
    return Results.Ok(new { ok = true });
});

me.MapPost("/lembretes", async (LembreteReq req, HttpContext http, Banco banco) =>
{
    var nome = (req.NomeExame ?? "").Trim();
    if (nome.Length is 0 or > 120 || Seguranca.Suspeito(nome)) return Erro(400, "Nome do exame inválido.");
    if (!TentarData(req.DataSugerida, out var dataSugerida)) return Erro(400, "Data inválida.");
    var status = req.Status ?? "pendente";
    if (!StatusValido(status)) return Erro(400, "Status inválido.");

    var id = req.Id ?? Guid.NewGuid();
    await Repositorio.ExecutarAsync(banco,
        @"IF NOT EXISTS (SELECT 1 FROM dbo.Lembretes WHERE Id = @id)
              INSERT INTO dbo.Lembretes (Id, UsuarioId, NomeExame, DataSugerida, Status) VALUES (@id, @u, @n, @d, @s);",
        ("@id", id), ("@u", Uid(http)), ("@n", nome), ("@d", dataSugerida), ("@s", status));
    return Results.Json(new { id }, statusCode: 201);
});

me.MapPatch("/lembretes/{id:guid}", async (Guid id, StatusReq req, HttpContext http, Banco banco) =>
{
    if (!StatusValido(req.Status)) return Erro(400, "Status inválido.");
    var linhas = await Repositorio.ExecutarAsync(banco,
        "UPDATE dbo.Lembretes SET Status = @s WHERE Id = @id AND UsuarioId = @u",
        ("@s", req.Status), ("@id", id), ("@u", Uid(http)));
    return linhas == 0 ? Erro(404, "Lembrete não encontrado.") : Results.Ok(new { ok = true });
});

me.MapPost("/triagens", async (TriagemReq req, HttpContext http, Banco banco) =>
{
    if (req.Resultado.ValueKind != JsonValueKind.Object || req.Respostas.ValueKind != JsonValueKind.Object)
        return Erro(400, "Triagem inválida.");
    var especialista = (req.Especialista ?? "").Trim();
    if (especialista.Length is 0 or > 60) return Erro(400, "Especialista inválido.");
    if (req.NivelAlerta is not ("leve" or "moderado" or "urgente")) return Erro(400, "Nível de alerta inválido.");
    var resultadoJson = req.Resultado.GetRawText();
    if (resultadoJson.Length > 200_000) return Erro(400, "Triagem grande demais.");

    var id = req.Id ?? Guid.NewGuid();
    await Repositorio.ExecutarAsync(banco,
        @"IF NOT EXISTS (SELECT 1 FROM dbo.Triagens WHERE Id = @id)
              INSERT INTO dbo.Triagens (Id, UsuarioId, EspecialistaPrincipal, NivelAlerta, RespostasJson, ResultadoJson)
              VALUES (@id, @u, @e, @n, @resp, @res);",
        ("@id", id), ("@u", Uid(http)), ("@e", especialista), ("@n", req.NivelAlerta),
        ("@resp", req.Respostas.GetRawText()), ("@res", resultadoJson));
    return Results.Json(new { id }, statusCode: 201);
});

me.MapPut("/palavra-chave", async (PalavraChaveReq req, HttpContext http, Banco banco) =>
{
    var palavraChave = (req.PalavraChave ?? "").Trim();
    if (palavraChave.Length is 0 or > 60 || Seguranca.Suspeito(palavraChave))
        return Erro(400, "Informe uma palavra chave válida.");
    var (hash, salt) = Seguranca.GerarHash(palavraChave);
    await Repositorio.ExecutarAsync(banco,
        "UPDATE dbo.Usuarios SET PalavraChaveHash = @h, PalavraChaveSalt = @s WHERE Id = @id",
        ("@h", hash), ("@s", salt), ("@id", Uid(http)));
    return Results.Ok(new { ok = true });
});

me.MapPost("/senha", async (TrocarSenhaReq req, HttpContext http, Banco banco) =>
{
    var usuario = await Repositorio.BuscarUsuarioAsync(banco, "Id = @v", ("@v", Uid(http)));
    if (usuario is null) return Erro(401, "Sessão expirada. Entre novamente.");
    if (!Seguranca.Verificar(req.SenhaAtual ?? "", usuario.SenhaHash, usuario.SenhaSalt))
        return Erro(401, "Senha atual incorreta.");
    var nova = req.SenhaNova ?? "";
    if (nova.Length is < 15 or > 200) return Erro(400, "A nova senha deve ter pelo menos 15 caracteres.");

    var (hash, salt) = Seguranca.GerarHash(nova);
    await Repositorio.ExecutarAsync(banco, "UPDATE dbo.Usuarios SET SenhaHash = @h, SenhaSalt = @s WHERE Id = @id; DELETE FROM dbo.Sessoes WHERE UsuarioId = @id;",
        ("@h", hash), ("@s", salt), ("@id", usuario.Id));
    await Repositorio.LogAsync(banco, "senha_alterada", usuario.Email, Ip(http));
    return Results.Ok(new { ok = true });
});

me.MapPost("/2fa/ativar", async (Ativar2FAReq req, HttpContext http, Banco banco) =>
{
    var segredo = (req.Segredo ?? "").Trim().ToUpperInvariant();
    if (!Seguranca.SegredoValido(segredo)) return Erro(400, "Chave da verificação inválida.");
    var passo = Seguranca.PassoTotp(segredo, req.Codigo ?? "");
    if (passo < 0)
        return Erro(400, "Código incorreto. Confira se a chave foi digitada igual (sem trocar a letra O pelo número 0), " +
                         "se o tipo é \"Baseado no tempo\" e se a data e a hora do celular estão no automático.");

    await Repositorio.ExecutarAsync(banco,
        "UPDATE dbo.Usuarios SET DoisFatoresAtivo = 1, DoisFatoresSegredo = @s, DoisFatoresUltimoPasso = @p WHERE Id = @id",
        ("@s", protetor.Protect(segredo)), ("@p", passo), ("@id", Uid(http)));
    await Repositorio.LogAsync(banco, "2fa_ativada", Uid(http).ToString(), Ip(http));
    return Results.Ok(new { ok = true });
});

me.MapPost("/2fa/desativar", async (CodigoReq req, HttpContext http, Banco banco) =>
{
    var usuario = await Repositorio.BuscarUsuarioAsync(banco, "Id = @v", ("@v", Uid(http)));
    if (usuario is null || !usuario.DoisFatoresAtivo || usuario.DoisFatoresSegredo is null)
        return Erro(400, "A verificação em duas etapas não está ativa.");
    if (Seguranca.PassoTotp(LerSegredo(usuario.DoisFatoresSegredo), req.Codigo ?? "") < 0) return Erro(400, "Código incorreto.");

    await Repositorio.ExecutarAsync(banco,
        "UPDATE dbo.Usuarios SET DoisFatoresAtivo = 0, DoisFatoresSegredo = NULL, DoisFatoresUltimoPasso = NULL WHERE Id = @id",
        ("@id", usuario.Id));
    await Repositorio.LogAsync(banco, "2fa_desativada", usuario.Email, Ip(http));
    return Results.Ok(new { ok = true });
});

app.Logger.LogInformation("Vital Life rodando. Abra http://localhost:5080 no navegador.");
app.Run();

string LerSegredo(string valor) { try { return protetor.Unprotect(valor); } catch (System.Security.Cryptography.CryptographicException) { return ""; } }

// =====================================================================
// FUNÇÕES DE APOIO
// =====================================================================
static IResult Erro(int status, string mensagem) => Results.Json(new { mensagem }, statusCode: status);

static Guid Uid(HttpContext http) => (Guid)http.Items["uid"]!;

static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

static string SoDigitos(string? texto) => new((texto ?? "").Where(char.IsDigit).ToArray());

static bool EmailValido(string email) => Regex.IsMatch(email, @"^[^\s@]+@[^\s@]+\.[^\s@]{2,}$");

static bool StatusValido(string? status) => status is "pendente" or "concluido" or "ignorado";

static bool TentarData(string? texto, out DateTime data) =>
    DateTime.TryParseExact(texto, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out data);

// Data enviada pelo site ou, se não vier, a data de hoje no horário de Brasília
static DateTime DataOuHoje(string? texto) =>
    TentarData(texto, out var data) ? data : DateTime.UtcNow.AddHours(-3).Date;
