using System.Reflection;
using System.Windows;

namespace WebRadio.App
{
    public partial class AboutWindow : Window
    {
        public AboutWindow()
        {
            InitializeComponent();
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            VersionLabel.Text = "Sonara Desktop " + version.ToString(3);
        }

        private void OnClose(object sender, RoutedEventArgs e) => Close();
    }
}
