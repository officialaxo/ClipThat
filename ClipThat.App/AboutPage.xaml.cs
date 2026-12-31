using System.Windows.Controls;
using ClipThat.Core;

namespace ClipThat.App;

public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        Subtitle.Text += $" Version {Updates.Current}.";
    }
}
