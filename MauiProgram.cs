using VitalLife.Mobile.Servicos;
using VitalLife.Mobile.ViewModels;
using VitalLife.Mobile.Views;
namespace VitalLife.Mobile;
public static class MauiProgram
{
    // Em produção, o endereço vem da configuração de implantação (Azure Container Apps)
    public const string EnderecoApi = "https://api.vitallife.exemplo.br/";
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddSingleton<SessaoService>();
        builder.Services.AddSingleton<BancoLocal>();
        builder.Services.AddSingleton(new HttpClient { BaseAddress = new Uri(EnderecoApi), Timeout = TimeSpan.FromSeconds(20) });
        builder.Services.AddSingleton<ApiClient>();
        builder.Services.AddSingleton<SincronizacaoService>();
        builder.Services.AddSingleton<INavegacao, NavegacaoShell>();
        // MVVM: cada tela recebe seu ViewModel por injeção de dependências
        builder.Services.AddTransient<LoginViewModel>();
        builder.Services.AddTransient<PainelViewModel>();
        builder.Services.AddTransient<RotinaViewModel>();
        builder.Services.AddTransient<LembretesViewModel>();
        builder.Services.AddTransient<LoginPage>();
        builder.Services.AddTransient<PainelPage>();
        builder.Services.AddTransient<RotinaPage>();
        builder.Services.AddTransient<LembretesPage>();
        return builder.Build();
    }
}
