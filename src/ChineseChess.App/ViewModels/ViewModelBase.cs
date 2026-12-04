using CommunityToolkit.Mvvm.ComponentModel;

namespace ChineseChess.App.ViewModels;

/// <summary>所有 ViewModel 的基类。</summary>
public abstract class ViewModelBase : ObservableObject
{
    public virtual void Dispose() { }
}
