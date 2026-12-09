using UserControl = System.Windows.Controls.UserControl;

namespace WriteLite.Views.Pages;

public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        var version = typeof(AboutPage).Assembly.GetName().Version;
        VersionText.Text = version is null ? "WRITELITE" : $"ВЕРСИЯ {version.Major}.{version.Minor}.{version.Build}";
    }
}
