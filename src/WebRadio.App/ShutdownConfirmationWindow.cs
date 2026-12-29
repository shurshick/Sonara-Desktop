using System.Windows;
using System.Windows.Controls;

namespace WebRadio.App
{
    public sealed class ShutdownConfirmationWindow : Window
    {
        public ShutdownConfirmationWindow(int minutes)
        {
            Title = "Sonara — таймер сна";
            Width = 460; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty, "WindowBrush");
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock {
                Text = "Запустить таймер на " + minutes + " мин с выключением компьютера?",
                TextWrapping = TextWrapping.Wrap, FontSize = 16 });
            panel.Children.Add(new TextBlock {
                Text = "По окончании радио остановится, а Windows выключится через 30 секунд без повторного подтверждения. Сохраните работу заранее. Отмена таймера или полный выход из Sonara до его окончания отменит выключение.",
                Margin = new Thickness(0, 12, 0, 16), TextWrapping = TextWrapping.Wrap });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var cancel = new Button { Content = "Отмена", IsCancel = true, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var accept = new Button { Content = "Запустить таймер", Padding = new Thickness(14, 11, 14, 11) };
            cancel.Click += (s, e) => DialogResult = false;
            accept.Click += (s, e) => DialogResult = true;
            buttons.Children.Add(cancel); buttons.Children.Add(accept); panel.Children.Add(buttons);
            Content = panel;
            Loaded += (s, e) => cancel.Focus();
        }
    }
}
