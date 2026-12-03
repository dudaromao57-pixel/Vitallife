using System.Windows.Input;
using VitalLife.Mobile.Modelos;
using VitalLife.Mobile.Servicos;
namespace VitalLife.Mobile.ViewModels;
public sealed class LoginViewModel : BaseViewModel
{
    private readonly ApiClient _api;
    private readonly SessaoService _sessao;
    private readonly INavegacao _navegacao;
    private string? _tokenPendente;
    private string _login = string.Empty, _senha = string.Empty, _codigo = string.Empty, _mensagem = string.Empty;
    private bool _exibirCodigo;
    public LoginViewModel(ApiClient api, SessaoService sessao, INavegacao navegacao)
    {
        (_api, _sessao, _navegacao) = (api, sessao, navegacao);
        EntrarCommand = new Command(async () => await EntrarAsync());
    }
    public string Login { get => _login; set => DefinirValor(ref _login, value); }
    public string Senha { get => _senha; set => DefinirValor(ref _senha, value); }
    public string Codigo { get => _codigo; set => DefinirValor(ref _codigo, value); }
    public string Mensagem { get => _mensagem; set => DefinirValor(ref _mensagem, value); }
    public bool ExibirCodigo { get => _exibirCodigo; set => DefinirValor(ref _exibirCodigo, value); }
   public ICommand EntrarCommand { get; }
    /// <summary>Se já houver sessão salva, vai direto ao painel.</summary>
    public async Task VerificarSessaoAsync()
    {
        if (await _sessao.ObterTokenAsync() is not null) await _navegacao.IrParaAsync("//principal");
    }
   private async Task EntrarAsync()
   {
       Ocupado = true;
       Mensagem = string.Empty;
       try
       {
           var resultado = _tokenPendente is null
               ? await _api.EntrarAsync(new LoginDto(Login.Trim(), Senha))
               : await _api.ConfirmarSegundoFatorAsync(_tokenPendente, Codigo.Trim());
           if (resultado is null || !resultado.Sucesso) { Mensagem = resultado?.Mensagem ?? "Falha ao entrar."; return; }
            if (resultado.Exige2FA)
            {
                _tokenPendente = resultado.Token;
                ExibirCodigo = true;
                Mensagem = "Informe o código do aplicativo autenticador.";
                return;
            }
            await _sessao.SalvarTokenAsync(resultado.Token!);
            (Senha, Codigo, _tokenPendente, ExibirCodigo) = (string.Empty, string.Empty, null, false);
            await _navegacao.IrParaAsync("//principal");
        }
        catch (HttpRequestException) { Mensagem = "Sem conexão com o servidor."; }
        finally { Ocupado = false; }
    }
}
