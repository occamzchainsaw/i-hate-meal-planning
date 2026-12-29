using Avalonia.Controls;
using MealPlanning.Core;

namespace MealPlanning.App.Pages;

/// <summary>Shown until the app is connected to a server.</summary>
sealed class ConnectPage : Page
{
    readonly TextBox _server = Ui.Input("Address of the server", example: "https://server.example.ts.net:8443"), _code = Ui.Input("Code", example: "ABCD-EFGH");
    string? _error;
    bool _working;

    public override string Title => "Connect to your server";
    public override bool Typing => true;

    public override Control Body()
    {
        PlainItemPage.Detach(_server, _code);
        return Ui.Column(12, Ui.Labelled("Address of the server", _server), Ui.Labelled("Code", _code),
            Ui.Text("To get a code, run the pair command on the server. It is in the README.", 14, Ui.Muted), _error is null ? null : Ui.Warning(_error));
    }

    public override Control Bar()
    {
        var b = Ui.Primary(_working ? "Connecting" : "Connect", Connect);
        b.IsEnabled = !_working;
        return b;
    }

    async void Connect()
    {
        if (string.IsNullOrWhiteSpace(_server.Text) || string.IsNullOrWhiteSpace(_code.Text)) { _error = "Fill in both the address and the code."; Redraw(); return; }
        (_working, _error) = (true, null);
        Redraw();
        _error = await Model.ConnectAsync(_server.Text, _code.Text);
        _working = false;
        if (_error is null) Shell.GoHome();
        else Redraw();
    }
}

sealed class SettingsPage : Page
{
    string? _check;

    public override string Title => "Settings";

    public override Control Body() => Ui.Column(12,
        Ui.Heading("Server"),
        Ui.Card(Ui.Column(4, Ui.Text(Model.Connection?.Server ?? ""), Ui.Small(Model.Online ? $"Connected. Version {Model.Server?.Version ?? "unknown"}" : "No connection"))),
        Ui.Confirm("Disconnect this device", "Really disconnect? You need a new code to connect again.", () => { Model.Disconnect(); Shell.GoHome(); }),
        Ui.Heading("Colours"),
        Ui.Even(8, new[] { (Colours.System, "System"), (Colours.Light, "Light"), (Colours.Dark, "Dark") }.Select(c => Ui.Choice(c.Item2, Model.Colours == c.Item1, () =>
        {
            Model.SetColours(c.Item1);
            Shell.UseColours();
            Redraw();
        }))),
        Ui.Heading("App"),
        Ui.Card(Ui.Column(4, Ui.Text($"Version {Updates.CurrentText}"), _check is null ? null : Ui.Small(_check))),
        Ui.Secondary("Check for updates", async () =>
        {
            var asked = await Shell.CheckForUpdateAsync();
            _check = !asked ? "Could not reach GitHub to check." : Shell.UpdateVersion is { } v ? $"Version {v} is available." : "No newer version found.";
            Redraw();
        }));
}
