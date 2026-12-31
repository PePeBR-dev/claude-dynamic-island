using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public partial class VolumeView : UserControl, IIslandView
{
    public double PreferredHeight => 232;

    public VolumeView()
    {
        InitializeComponent();
        DataContext = Hub.Audio;
        Loaded += (_, _) =>
        {
            Hub.Audio.Sessions.CollectionChanged -= OnSessionsChanged;
            Hub.Audio.Sessions.CollectionChanged += OnSessionsChanged;
            UpdateEmpty();
        };
        Unloaded += (_, _) => Hub.Audio.Sessions.CollectionChanged -= OnSessionsChanged;   // a tela é solta ao recolher
    }

    void OnSessionsChanged(object? s, NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    void UpdateEmpty() =>
        EmptyText.Visibility = Hub.Audio.Sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    void MuteMaster_Click(object sender, RoutedEventArgs e) => Hub.Audio.ToggleMasterMute();

    void MuteApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is AppVolume app) app.ToggleMute();
    }
}
