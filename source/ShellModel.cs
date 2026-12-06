#if NET10_0_OR_GREATER
using CommunityToolkit.Mvvm.ComponentModel;
public partial class ShellModel : ObservableObject {
    [ObservableProperty] private string heading = "Подключение";
}
#endif
