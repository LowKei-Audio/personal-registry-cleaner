using System.Windows;
using Hivewright.ViewModels;

namespace Hivewright;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }
}
