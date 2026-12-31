using System;
using System.Windows;
using System.Windows.Controls;

namespace ClaudeIsland.Views;

/// <summary>Sub-página das Configurações: uma barrinha "← Configurações" em cima de outra tela (IAs, Microfone e voz).</summary>
public sealed class SubPage : UserControl, IIslandView
{
    readonly IIslandView _inner;
    public double PreferredHeight => Math.Min(346, _inner.PreferredHeight + 36);   // a janela da ilha tem 440 de altura

    public SubPage(string title, UserControl inner, Action back)
    {
        _inner = (IIslandView)inner;

        var backBtn = new Button
        {
            Style = (Style)Application.Current.FindResource("PillButton"),
            Content = "←  Configurações",
            HorizontalAlignment = HorizontalAlignment.Left
        };
        backBtn.Click += (_, _) => back();

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(backBtn);
        head.Children.Add(new TextBlock
        {
            Text = title, FontWeight = FontWeights.SemiBold, Opacity = 0.8,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0)
        });

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(head);
        Grid.SetRow(inner, 1);
        grid.Children.Add(inner);
        Content = grid;
    }
}
