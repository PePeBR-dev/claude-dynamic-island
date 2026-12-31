using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public partial class AiView : UserControl, IIslandView
{
    public double PreferredHeight => 340;

    bool _loading;
    AiProvider _sel;

    public AiView()
    {
        InitializeComponent();
        _sel = AiCatalog.Get(Hub.Settings.ActiveProvider);
        LoadValues();
    }

    // ------------------------------------------------------------------
    void LoadValues()
    {
        _loading = true;
        var s = Hub.Settings;

        ModeAutoBtn.IsChecked = s.AiMode == AiMode.Auto;
        ModeManualBtn.IsChecked = s.AiMode == AiMode.Manual;
        UpdateModeHint();

        BuildProviderChips();
        ShowProvider();
        _loading = false;
    }

    void BuildProviderChips()
    {
        ProviderPanel.Children.Clear();
        foreach (var p in AiCatalog.All)
        {
            var rb = new RadioButton
            {
                Style = (Style)FindResource("Chip"),
                GroupName = "prov",
                Tag = p.Id,
                Content = $"{p.Icon} {p.Name}" + (Hub.Settings.HasKey(p.Id) ? " ✓" : ""),
                Margin = new Thickness(0, 0, 6, 6),
                IsChecked = p.Id == _sel.Id
            };
            rb.Checked += Provider_Checked;
            ProviderPanel.Children.Add(rb);
        }
    }

    void Provider_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton rb || rb.Tag is not string id) return;
        _sel = AiCatalog.Get(id);
        Hub.Settings.ActiveProvider = id;
        Hub.Settings.Save();
        ShowProvider();
    }

    void ShowProvider()
    {
        ProvTitle.Text = $"{_sel.Icon} {_sel.Name}";
        ProvHint.Text = _sel.Tagline;
        KeyBox.Clear();
        ModelBox.Text = Hub.Settings.GetModel(_sel.Id);
        ModelHintText.Text = _sel.ModelHint;
        KeyStatus.Text = Hub.Settings.HasKey(_sel.Id) ? "✓ Conectada" : "Sem chave ainda";
        TestResult.Text = "";

        bool cc = _sel.Wire == AiWire.ClaudeCode;
        KeyRow.Visibility = cc ? Visibility.Collapsed : Visibility.Visible;
        ConnectBtn.Visibility = cc ? Visibility.Visible : Visibility.Collapsed;
        PageBtn.Content = cc ? "O que é o Claude Code" : "Abrir página para criar a chave";
        if (cc) _ = RefreshClaudeCodeAsync();
    }

    // ---------------- Claude Code (conta do Claude, sem chave) ----------------
    async System.Threading.Tasks.Task RefreshClaudeCodeAsync()
    {
        if (ClaudeCodeClient.FindExe() == null)
        {
            KeyStatus.Text = "Não encontrei o Claude Code neste PC. Instale pela página abaixo e volte aqui.";
            ConnectBtn.IsEnabled = false;
            return;
        }
        KeyStatus.Text = "Verificando a conta…";
        bool ok = await ClaudeCodeClient.CheckAsync();
        if (_sel.Wire == AiWire.ClaudeCode) ShowClaudeCode(ok);
    }

    void ShowClaudeCode(bool ok)
    {
        ConnectBtn.IsEnabled = true;
        ConnectBtn.Content = ok ? "Trocar de conta" : "Conectar minha conta do Claude";
        KeyStatus.Text = ok ? "✓ Conectada. As respostas usam o limite do seu plano do Claude." : "Ainda não conectada.";
        _loading = true;
        BuildProviderChips();
        _loading = false;
    }

    async void Connect_Click(object sender, RoutedEventArgs e)
    {
        ConnectBtn.IsEnabled = false;
        KeyStatus.Text = "Entre na sua conta pelo navegador. Se pedir um código, cole na janela preta que abriu.";
        try
        {
            bool ok = await ClaudeCodeClient.LoginAsync();
            if (_sel.Wire != AiWire.ClaudeCode) return;
            ShowClaudeCode(ok);
            if (!ok) KeyStatus.Text = "O login não foi concluído. Tente de novo.";
        }
        catch (Exception ex) { ConnectBtn.IsEnabled = true; KeyStatus.Text = "✗ " + ex.Message; }
    }

    void Model_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading || _sel.Wire != AiWire.ClaudeCode) return;   // nas outras, o botão Salvar cuida disso
        Hub.Settings.SetModel(_sel.Id, ModelBox.Text);
        Hub.Settings.Save();
    }

    void UpdateModeHint()
    {
        ModeHint.Text = Hub.Settings.AiMode == AiMode.Auto
            ? "Usa o Claude primeiro. Se não estiver conectado, bater no limite ou falhar, passa para Groq, Gemini e ChatGPT (só as que têm chave)."
            : $"Usa só a IA selecionada abaixo ({_sel.Name}).";
    }

    // ------------------------------------------------------------------
    void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton rb) return;
        Hub.Settings.AiMode = rb.Tag as string == "auto" ? AiMode.Auto : AiMode.Manual;
        Hub.Settings.Save();
        UpdateModeHint();
    }

    void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        var s = Hub.Settings;
        if (!string.IsNullOrWhiteSpace(KeyBox.Password)) s.SetKey(_sel.Id, KeyBox.Password);
        s.SetModel(_sel.Id, ModelBox.Text);
        s.Save();
        AfterKeyChange("Salvo ✓");
    }

    void RemoveKey_Click(object sender, RoutedEventArgs e)
    {
        Hub.Settings.SetKey(_sel.Id, "");
        Hub.Settings.Save();
        AfterKeyChange("Chave removida");
    }

    void AfterKeyChange(string status)
    {
        _loading = true;
        BuildProviderChips();
        _loading = false;
        KeyBox.Clear();
        KeyStatus.Text = Hub.Settings.HasKey(_sel.Id) ? "✓ Conectada · " + status : status;
    }

    void GetKey_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_sel.KeyUrl) { UseShellExecute = true }); } catch { }
    }

    async void Test_Click(object sender, RoutedEventArgs e)
    {
        var s = Hub.Settings;
        var key = s.GetKey(_sel.Id);
        if (string.IsNullOrWhiteSpace(key)) { TestResult.Text = _sel.Wire == AiWire.ClaudeCode ? "Conecte sua conta do Claude antes." : $"Cole a chave da {_sel.Name} e clique em Salvar antes."; return; }

        // usa o modelo que está digitado, mesmo sem ter salvo
        var model = string.IsNullOrWhiteSpace(ModelBox.Text) ? s.GetModel(_sel.Id) : ModelBox.Text.Trim();

        TestBtn.IsEnabled = false;
        TestResult.Text = "Pensando…";
        var sw = Stopwatch.StartNew();
        try
        {
            var text = await AiClient.CompleteAsync(_sel, key, model,
                "Responda em português, em no máximo 2 frases.", TestBox.Text);
            TestResult.Text = $"✓ {_sel.Name} · {model} · {sw.Elapsed.TotalSeconds:0.0}s\n{text.Trim()}";
        }
        catch (Exception ex)
        {
            TestResult.Text = $"✗ {_sel.Name}: {ex.Message}";
        }
        finally { TestBtn.IsEnabled = true; }
    }
}
