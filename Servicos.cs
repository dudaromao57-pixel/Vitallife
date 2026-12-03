using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using SQLite;
using VitalLife.Mobile.Modelos;
namespace VitalLife.Mobile.Servicos;
/// <summary>Guarda o token no armazenamento seguro do sistema (Keystore no Android, Keychain no iOS).</summary>
public sealed class SessaoService
{
    private const string Chave = "vitallife_token";
    public Task<string?> ObterTokenAsync() => SecureStorage.Default.GetAsync(Chave);
    public Task SalvarTokenAsync(string token) => SecureStorage.Default.SetAsync(Chave, token);
    public void Encerrar() => SecureStorage.Default.Remove(Chave);
}
public sealed class ApiClient
{
    private readonly HttpClient _http;
    private readonly SessaoService _sessao;
    public ApiClient(HttpClient http, SessaoService sessao) => (_http, _sessao) = (http, sessao);
    public async Task<ResultadoLoginDto?> EntrarAsync(LoginDto dto)
    {
        var resposta = await _http.PostAsJsonAsync("api/auth/login", dto);
        return await LerResultadoLoginAsync(resposta);
    }
    public async Task<ResultadoLoginDto?> ConfirmarSegundoFatorAsync(string tokenPendente, string codigo)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "api/auth/2fa") { Content = JsonContent.Create(new SegundoFatorDto(codigo)) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenPendente);
        var resposta = await _http.SendAsync(req);
        return await LerResultadoLoginAsync(resposta);
    }
    // 429 (limite de tentativas) e outros erros podem vir sem corpo JSON
    private static async Task<ResultadoLoginDto?> LerResultadoLoginAsync(HttpResponseMessage resposta)
    {
        if (resposta.StatusCode == HttpStatusCode.TooManyRequests)
            return new ResultadoLoginDto(false, false, null, "Muitas tentativas. Aguarde um minuto.");
        if (resposta.Content.Headers.ContentType?.MediaType?.Contains("json") != true)
            return new ResultadoLoginDto(false, false, null, "Falha ao entrar.");
        return await resposta.Content.ReadFromJsonAsync<ResultadoLoginDto>();
    }
    public async Task<bool> EnviarRotinaAsync(RotinaDto dto)
    {
        using var req = await CriarAsync(HttpMethod.Put, $"api/rotina/{dto.Data:yyyy-MM-dd}");
        req.Content = JsonContent.Create(dto);
        var resposta = await _http.SendAsync(req);
        if (resposta.StatusCode == HttpStatusCode.Unauthorized) _sessao.Encerrar();
        return resposta.IsSuccessStatusCode;
    }
    public async Task<List<LembreteDto>> ListarLembretesAsync()
    {
        using var req = await CriarAsync(HttpMethod.Get, "api/lembretes");
        var resposta = await _http.SendAsync(req);
        resposta.EnsureSuccessStatusCode();
        return await resposta.Content.ReadFromJsonAsync<List<LembreteDto>>() ?? new();
   }
   public async Task<bool> ConcluirLembreteAsync(long id)
   {
       using var req = await CriarAsync(HttpMethod.Patch, $"api/lembretes/{id}/concluir");
       var resposta = await _http.SendAsync(req);
       if (resposta.StatusCode == HttpStatusCode.Unauthorized) _sessao.Encerrar();
       return resposta.IsSuccessStatusCode;
   }
    private async Task<HttpRequestMessage> CriarAsync(HttpMethod metodo, string rota)
    {
        var req = new HttpRequestMessage(metodo, rota);
        var token = await _sessao.ObterTokenAsync();
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return req;
    }
}
/// <summary>Banco SQLite local: permite registrar a rotina mesmo sem internet.</summary>
public sealed class BancoLocal
{
    private SQLiteAsyncConnection? _conexao;
    private async Task<SQLiteAsyncConnection> ConexaoAsync()
    {
        if (_conexao is not null) return _conexao;
        _conexao = new SQLiteAsyncConnection(Path.Combine(FileSystem.AppDataDirectory, "vitallife.db3"));
        await _conexao.CreateTableAsync<RotinaLocal>();
        return _conexao;
    }
   public async Task SalvarAsync(RotinaLocal r) => await (await ConexaoAsync()).InsertOrReplaceAsync(r);
    public async Task<RotinaLocal?> ObterAsync(string data) =>
        await (await ConexaoAsync()).Table<RotinaLocal>().Where(r => r.Data == data).FirstOrDefaultAsync();
    public async Task<List<RotinaLocal>> PendentesAsync() =>
        await (await ConexaoAsync()).Table<RotinaLocal>().Where(r => r.Pendente == true).ToListAsync();
    public async Task<List<RotinaLocal>> UltimosAsync(int dias) =>
        await (await ConexaoAsync()).Table<RotinaLocal>().OrderByDescending(r => r.Data).Take(dias).ToListAsync();
}
/// <summary>Navegação e mensagens, isoladas em interface para que os ViewModels não dependam das telas.</summary>
public interface INavegacao
{
    Task IrParaAsync(string rota);
    Task AlertarAsync(string titulo, string mensagem);
}
public sealed class NavegacaoShell : INavegacao
{
    public Task IrParaAsync(string rota) => Shell.Current.GoToAsync(rota);
    public Task AlertarAsync(string titulo, string mensagem) => Shell.Current.DisplayAlertAsync(titulo, mensagem, "OK");
}
/// <summary>Sincronização: envia os registros pendentes à API; o servidor aplica o mais recente por data.</summary>
public sealed class SincronizacaoService
{
    private readonly BancoLocal _banco;
    private readonly ApiClient _api;
    private readonly SemaphoreSlim _trava = new(1, 1);
    public SincronizacaoService(BancoLocal banco, ApiClient api) => (_banco, _api) = (banco, api);
   public void Iniciar() =>
       Connectivity.Current.ConnectivityChanged += async (_, e) =>
       {
            if (e.NetworkAccess == NetworkAccess.Internet) await SincronizarAsync();
       };
    public async Task<int> SincronizarAsync()
    {
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet) return 0;
        if (!await _trava.WaitAsync(0)) return 0; // já existe uma sincronização em andamento
        try
        {
            var enviados = 0;
            foreach (var r in await _banco.PendentesAsync())
            {
                var data = DateOnly.ParseExact(r.Data, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (!await _api.EnviarRotinaAsync(new RotinaDto(data, r.AguaLitros, r.HorasSono, r.Humor))) continue;
                r.Pendente = false;
                await _banco.SalvarAsync(r);
                enviados++;
            }
            return enviados;
        }
        catch (HttpRequestException) { return 0; } // sem conexão: tenta de novo na próxima mudança de rede
        finally { _trava.Release(); }
    }
}
