using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public partial class VolumeView : UserControl, IIslandView
{
    public double PreferredHeight => _choosing ? 300 : 244;

    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(2) };
    bool _choosing;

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
        Unloaded += (_, _) =>                                   // a tela é solta ao recolher
        {
            Hub.Audio.Sessions.CollectionChanged -= OnSessionsChanged;
            Choose(false);
        };
        _watch.Tick += (_, _) => ShowOutputs();                 // conectou um fone com a lista aberta: aparece
    }

    // ------------------------------------------------------------------
    //  Saída de som
    // ------------------------------------------------------------------
    void Choose(bool on)
    {
        _choosing = on;
        _watch.Stop();
        OutPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        AppsPanel.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        OutArrow.Text = on ? "\uE70E" : "\uE70D";
        OutNote.Visibility = Visibility.Collapsed;
        if (on) { ShowOutputs(); _watch.Start(); }
        else OutList.ItemsSource = null;
    }

    void ShowOutputs()
    {
        try
        {
            var all = AudioOutputs.List();
            if (OutList.ItemsSource is List<AudioOutput> old && old.Count > 0 && old.SequenceEqual(all)) return;
            OutList.ItemsSource = all;
            if (all.Count == 0) Note("Nenhuma saída de som encontrada");
            else OutNote.Visibility = Visibility.Collapsed;
        }
        catch { Note("Não consegui ver as saídas de som"); }
    }

    void Note(string text) { OutNote.Text = text; OutNote.Visibility = Visibility.Visible; }

    void Outputs_Click(object sender, RoutedEventArgs e)
    {
        Choose(!_choosing);
        (Window.GetWindow(this) as MainWindow)?.FitContent();
    }

    void Output_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AudioOutput o) return;
        bool ok = o.Current || AudioOutputs.Use(o.Id);
        Hub.Audio.SetActive(true);                              // já mostra o volume da nova saída
        ShowOutputs();
        if (!ok) Note("Não consegui trocar para " + o.Name);
    }

    // ------------------------------------------------------------------
    //  Volumes
    // ------------------------------------------------------------------
    void OnSessionsChanged(object? s, NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    void UpdateEmpty() =>
        EmptyText.Visibility = Hub.Audio.Sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    void MuteMaster_Click(object sender, RoutedEventArgs e) => Hub.Audio.ToggleMasterMute();

    void MuteApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is AppVolume app) app.ToggleMute();
    }
}
