using System.Windows.Input;
using VitalLife.Mobile.Modelos;
using VitalLife.Mobile.Servicos;
namespace VitalLife.Mobile.ViewModels;
public sealed class RotinaViewModel : BaseViewModel
{
    private readonly BancoLocal _banco;
    private readonly SincronizacaoService _sincronizacao;
    private readonly INavegacao _navegacao;
    private DateTime? _data = DateTime.Today;
    private double _agua, _sono, _humor = 3;
    public RotinaViewModel(BancoLocal banco, SincronizacaoService sincronizacao, INavegacao navegacao)
    {
        (_banco, _sincronizacao, _navegacao) = (banco, sincronizacao, navegacao);
       SalvarCommand = new Command(async () => await SalvarAsync());
   }
   public DateTime DataMaxima => DateTime.Today;
   // .NET MAUI 10: o DatePicker trabalha com DateTime? (data pode ficar vazia)
   public DateTime? Data { get => _data; set => DefinirValor(ref _data, value); }
   public double AguaLitros
   {
       get => _agua;
       set { if (DefinirValor(ref _agua, value)) Notificar(nameof(TextoAgua)); }
   }
   public double HorasSono
   {
       get => _sono;
       set { if (DefinirValor(ref _sono, value)) Notificar(nameof(TextoSono)); }
   }
    public double Humor
    {
        get => _humor;
        set { if (DefinirValor(ref _humor, Math.Round(value))) Notificar(nameof(TextoHumor)); }
    }
   public string TextoAgua => $"{AguaLitros:0.00} L";
   public string TextoSono => $"{HorasSono:0.0} h";
   public string TextoHumor => $"{Humor:0}";
   public ICommand SalvarCommand { get; }
    private async Task SalvarAsync()
    {
        if (Data is null) { await _navegacao.AlertarAsync("Rotina", "Escolha a data do registro."); return; }
        Ocupado = true;
        try
        {
            // Grava primeiro no aparelho (funciona sem internet) e depois tenta sincronizar
            await _banco.SalvarAsync(new RotinaLocal
            {
                Data = Data.Value.ToString("yyyy-MM-dd"),
                AguaLitros = (decimal)AguaLitros,
                HorasSono = (decimal)HorasSono,
                Humor = (byte)Humor,
                Pendente = true,
                AlteradoEm = DateTime.UtcNow
            });
            var enviados = await _sincronizacao.SincronizarAsync();
            await _navegacao.AlertarAsync("Rotina", enviados > 0
                ? "Registro salvo e sincronizado."
                : "Registro salvo no aparelho; será enviado quando houver conexão.");
        }
        finally { Ocupado = false; }
    }
}
