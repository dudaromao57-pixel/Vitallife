using System.Text.Json;

namespace VitalLife.Api;

// =====================================================================
// MODELOS (dados que chegam do site em JSON)
// =====================================================================

public sealed record CadastroReq(string? Nome, string? Sobrenome, string? Email, string? Telefone,
                                 string? Senha, string? PalavraChave, string? DataNasc, string? Sexo);

public sealed record LoginReq(string? Identificador, string? Senha);

public sealed record DoisFatoresReq(string? TokenTemporario, string? Codigo);

public sealed record RecuperarReq(string? Email, string? PalavraChave);

public sealed record RedefinirReq(string? TokenRecuperacao, string? NovaSenha);

public sealed record PerfilReq(decimal? Peso, decimal? Altura, bool? Fumante);

public sealed record RotinaReq(string? Data, decimal? AguaLitros, decimal? HorasSono, string? HumorDia);

public sealed record LembreteReq(Guid? Id, string? NomeExame, string? DataSugerida, string? Status);

public sealed record StatusReq(string? Status);

public sealed record TriagemReq(Guid? Id, string? Especialista, string? NivelAlerta,
                                JsonElement Respostas, JsonElement Resultado);

public sealed record PalavraChaveReq(string? PalavraChave);

public sealed record TrocarSenhaReq(string? SenhaAtual, string? SenhaNova);

public sealed record Ativar2FAReq(string? Segredo, string? Codigo);

public sealed record CodigoReq(string? Codigo);

// =====================================================================
// USUÁRIO COMO ESTÁ NO BANCO (tabela dbo.Usuarios)
// =====================================================================

public sealed record UsuarioDb(
    Guid Id, string Nome, string Sobrenome, string Email, string Telefone, DateTime DataNascimento, string Sexo,
    string SenhaHash, string SenhaSalt, string? PalavraChaveHash, string? PalavraChaveSalt,
    bool DoisFatoresAtivo, string? DoisFatoresSegredo, long? DoisFatoresUltimoPasso)
{
    // O que pode ir para o site: nunca envia hash de senha nem segredo da verificação em duas etapas
    public object Publico() => new
    {
        id = Id,
        nome = Nome,
        sobrenome = Sobrenome,
        email = Email,
        telefone = Telefone,
        dataNasc = DataNascimento.ToString("yyyy-MM-dd"),
        sexo = Sexo,
        temPalavraChave = PalavraChaveHash is not null,
        twoFAAtivo = DoisFatoresAtivo
    };
}
