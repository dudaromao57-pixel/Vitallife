using System.ComponentModel;
using System.Runtime.CompilerServices;
namespace VitalLife.Mobile.ViewModels;
/// <summary>Base do padrão MVVM: notifica a tela quando uma propriedade muda.</summary>
public abstract class BaseViewModel : INotifyPropertyChanged
{
    private bool _ocupado;
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Indica que uma operação está em andamento (exibida com ActivityIndicator).</summary>
    public bool Ocupado
    {
        get => _ocupado;
        set { if (DefinirValor(ref _ocupado, value)) Notificar(nameof(Livre)); }
    }
    public bool Livre => !Ocupado;
    protected bool DefinirValor<T>(ref T campo, T valor, [CallerMemberName] string? nome = null)
    {
        if (EqualityComparer<T>.Default.Equals(campo, valor)) return false;
        campo = valor;
        Notificar(nome);
        return true;
    }
    protected void Notificar([CallerMemberName] string? nome = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nome));
}
