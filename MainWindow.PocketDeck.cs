using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using SonarMidiController.App.PocketDeck;
using Forms = System.Windows.Forms;

namespace SonarMidiController.App;

public partial class MainWindow
{
    private readonly Forms.ToolStripItem _phoneMenu;
    private readonly string _deckDirectory;
    private readonly SemaphoreSlim _deckGate = new(1);
    private volatile PocketDeckServer? _deck;
    private bool _deckChanging;

    private async void PhoneToggle_Click(object? sender, EventArgs e)
    {
        if (_closed || _deckChanging) return;
        _deckChanging = true;
        bool starting = _deck is null;
        PhoneToggle.Content = "…";
        PhoneToggle.IsEnabled = PhoneEditor.IsEnabled = _phoneMenu.Enabled = false;
        try
        {
            await Task.Run(() => SetDeckAsync(starting));
        }
        catch (Exception ex)
        {
            _logger.Error("PocketDeck", "Server transition failed", ex);
            if (!_closed)
            {
                System.Windows.MessageBox.Show(this,
                    "PocketDeck non disponibile. Se è aperta la versione separata, chiudila e riprova.\n" +
                    ex.GetBaseException().Message, "PocketDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            _deckChanging = false;
            if (!_closed)
            {
                bool running = _deck != null;
                string state = running ? "ON" : "OFF";
                PhoneToggle.Content = state;
                PhoneToggle.Background = new System.Windows.Media.SolidColorBrush(
                    running ? System.Windows.Media.Color.FromRgb(23, 112, 87) : System.Windows.Media.Color.FromRgb(48, 54, 64));
                AutomationProperties.SetName(PhoneToggle, "PocketDeck " + state);
                PhoneToggle.ToolTip = running ? "Spegni il server " + _deck!.PhoneUrl : "Avvia il server per il telefono sulla rete locale";
                _phoneMenu.Text = "PocketDeck · " + state;
                PhoneToggle.IsEnabled = _phoneMenu.Enabled = true;
                PhoneEditor.IsEnabled = running;
            }
        }
    }

    private async Task SetDeckAsync(bool enabled)
    {
        await _deckGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (enabled && !_closed && _deck is null)
            {
                var (address, prefix) = PocketDeckServer.HomeNetwork();
                var server = new PocketDeckServer(_controller, () => _lastSnapshot, Dispatcher, _deckDirectory, address, prefix);
                try
                {
                    await server.StartAsync().ConfigureAwait(false);
                }
                catch
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
                _deck = server;
                server.StopRequested += () => Dispatcher.BeginInvoke(() =>
                {
                    if (_deck == server) PhoneToggle_Click(this, EventArgs.Empty);
                });
                _logger.Info("PocketDeck", "ON " + server.PhoneUrl);
            }
            else if (!enabled && _deck is { } current)
            {
                _deck = null;
                await current.DisposeAsync().ConfigureAwait(false);
                _logger.Info("PocketDeck", "OFF");
            }
        }
        finally { _deckGate.Release(); }
    }

    private void PhoneEditor_Click(object sender, RoutedEventArgs e)
    {
        if (_deck is not { } server) return;
        try { Process.Start(new ProcessStartInfo(server.EditorUrl) { UseShellExecute = true }); }
        catch (Exception) { System.Windows.MessageBox.Show(this, "Impossibile aprire il browser predefinito.", "PocketDeck"); }
    }

    private void ShutdownPocketDeck()
    {
        if (_deck is null && !_deckChanging) return;
        try { Task.Run(() => SetDeckAsync(false)).GetAwaiter().GetResult(); }
        catch (Exception ex) { _logger.Error("PocketDeck", "Shutdown failed", ex); }
    }
}
