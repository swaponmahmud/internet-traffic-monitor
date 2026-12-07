using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CloudCoreSipClient.Engine;

namespace CloudCoreSipClient;

public partial class MainWindow : Window
{
    private enum Page { Dialer, CallHistory, Contacts, Settings }

    private readonly BaresipEngine engine = new();
    private readonly PhoneDataStore phoneData = new();
    private readonly CallHistoryTracker historyTracker = new();
    private readonly DispatcherTimer callDurationTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private long? callConnectedAt;
    private Page page;
    private Page pageBeforeSettings;
    private SipCallState previousCallState;
    private Guid? editingContactId;
    private bool busy;
    private bool closing;
    private bool readyToClose;
    private string? accountNotice;
    private string? callNotice;

    public MainWindow()
    {
        InitializeComponent();
        callDurationTimer.Tick += (_, _) => RenderCallDuration(engine.Status.Call);
        engine.StatusChanged += Engine_StatusChanged;
        ShowPage(Page.Dialer);
        RenderStatus();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AccountSettingsStore.Load() is { } settings)
            {
                ServerInput.Text = settings.Server ?? "";
                UsernameInput.Text = settings.Username ?? "";
                AuthUsernameInput.Text = settings.AuthUsername ?? "";
                TransportInput.SelectedIndex = (int)settings.Transport;
                if (settings.ProtectedPassword is { } password)
                {
                    PasswordInput.Password = AccountSettingsStore.UnprotectPassword(password);
                    RememberPasswordInput.IsChecked = true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or CryptographicException or FormatException)
        {
            accountNotice = "Saved SIP settings could not be loaded. Enter your account details to connect.";
        }

        RenderStatus();
        SettingsButton.Focus();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (page == Page.Settings)
        {
            ShowPage(pageBeforeSettings);
            SettingsButton.Focus();
            return;
        }

        pageBeforeSettings = page;
        ShowPage(Page.Settings);
        if (AccountFields.IsEnabled && ServerInput.Text.Length == 0)
            ServerInput.Focus();
        else if (AccountFields.IsEnabled && PasswordInput.Password.Length == 0)
            PasswordInput.Focus();
        else if (ConnectionButton.IsEnabled)
            ConnectionButton.Focus();
    }

    private void Navigation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string name } && Enum.TryParse<Page>(name, out var target))
            ShowPage(target);
    }

    private void ShowPage(Page target)
    {
        page = target;
        DialerPanel.Visibility = target == Page.Dialer ? Visibility.Visible : Visibility.Collapsed;
        CallHistoryPanel.Visibility = target == Page.CallHistory ? Visibility.Visible : Visibility.Collapsed;
        ContactsPanel.Visibility = target == Page.Contacts ? Visibility.Visible : Visibility.Collapsed;
        SipSettingsPanel.Visibility = target == Page.Settings ? Visibility.Visible : Visibility.Collapsed;
        MainNavigation.Visibility = target == Page.Settings ? Visibility.Collapsed : Visibility.Visible;
        SettingsButton.ToolTip = target == Page.Settings ? "Close SIP settings" : "Open SIP settings";

        HighlightPage(DialerNavigationButton, target == Page.Dialer);
        HighlightPage(HistoryNavigationButton, target == Page.CallHistory);
        HighlightPage(ContactsNavigationButton, target == Page.Contacts);
        HighlightPage(SettingsButton, target == Page.Settings);

        if (target == Page.CallHistory)
            LoadCallHistory();
        else if (target == Page.Contacts)
            LoadContacts();
        PageScrollViewer.ScrollToTop();
    }

    private void HighlightPage(Button button, bool selected)
    {
        if (selected)
            button.Background = (Brush)FindResource("ConnectionNeutral");
        else
            button.ClearValue(BackgroundProperty);
    }

    private void Engine_StatusChanged(object? sender, SipStatus status)
    {
        var observedAt = DateTimeOffset.Now;
        long observedTimestamp = Stopwatch.GetTimestamp();
        _ = Dispatcher.InvokeAsync(() =>
        {
            UpdateCallTimer(status.Call, observedTimestamp);
            ApplyEngineStatus(status, observedAt);
        });
    }

    private void UpdateCallTimer(SipCallState state, long observedTimestamp)
    {
        if (state == SipCallState.Connected && !closing)
        {
            callConnectedAt ??= observedTimestamp;
            callDurationTimer.Start();
        }
        else
        {
            callConnectedAt = null;
            callDurationTimer.Stop();
        }
    }

    private void RenderCallDuration(SipCallState state)
    {
        if (state != SipCallState.Connected || callConnectedAt is not { } connectedAt)
        {
            CallDuration.Visibility = Visibility.Collapsed;
            CallDuration.Text = "00:00";
            return;
        }

        var elapsed = Stopwatch.GetElapsedTime(connectedAt);
        CallDuration.Text = elapsed.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(long)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}")
            : elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
        CallDuration.Visibility = Visibility.Visible;
    }

    private void ApplyEngineStatus(SipStatus status, DateTimeOffset observedAt)
    {
        if (historyTracker.Observe(status, observedAt) is { } completed)
            SaveCallHistory(completed);

        bool newIncoming = previousCallState != SipCallState.Incoming && status.Call == SipCallState.Incoming;
        previousCallState = status.Call;
        if (newIncoming && engine.Status.Call == SipCallState.Incoming && !closing)
            ShowPage(Page.Dialer);

        RenderStatus();
        if (newIncoming && AnswerButton.IsEnabled && AnswerButton.IsVisible)
            AnswerButton.Focus();
    }

    private void RenderStatus()
    {
        var status = engine.Status;
        var registered = status.Registration == SipRegistrationState.Registered;
        var connecting = status.Registration == SipRegistrationState.Registering;
        var idle = status.Call == SipCallState.Idle;
        var incoming = status.Call == SipCallState.Incoming;
        var canAct = !busy && !closing;

        RegistrationStatus.Text = status.Registration switch
        {
            SipRegistrationState.Registering => "Connecting…",
            SipRegistrationState.Registered => "✓ Connected",
            SipRegistrationState.Failed => "Registration failed",
            _ => "Offline"
        };
        ConnectionBadge.Background = (Brush)FindResource(registered ? "ConnectionHealthy" : "ConnectionNeutral");
        RegistrationStatus.Foreground = (Brush)FindResource(registered ? "ConnectionHealthyText" : "MutedText");
        AccountFields.IsEnabled = canAct && idle && !registered && !connecting;
        ConnectionButton.IsEnabled = canAct && idle;
        ConnectionButton.Content = registered ? "_Disconnect" : connecting ? "_Cancel" : "_Connect";
        AccountNotice.Text = accountNotice ?? (status.Registration == SipRegistrationState.Failed ? status.Message : null) ?? "";

        CallStatus.Text = status.Call switch
        {
            SipCallState.Calling => "Calling…",
            SipCallState.Incoming => "Incoming call",
            SipCallState.Connected => "Call in progress",
            _ => "No active call"
        };
        PeerText.Text = idle ? "" : CallPeerLabel.GetUser(status.Peer) ?? "Unknown number";
        PeerText.Visibility = PeerText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RenderCallDuration(status.Call);
        DialEntryPanel.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        DestinationInput.IsEnabled = canAct && registered && idle;
        DialButton.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        DialButton.IsEnabled = DestinationInput.IsEnabled && !string.IsNullOrWhiteSpace(DestinationInput.Text);
        AnswerButton.Visibility = incoming ? Visibility.Visible : Visibility.Collapsed;
        AnswerButton.IsEnabled = canAct && incoming;
        EndButton.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        EndButton.IsEnabled = canAct && !idle;
        EndButton.Content = incoming ? "_Decline" : "_End call";
        var idleNotice = registered ? "Ready to make and receive calls." : "Open Settings to connect your SIP account.";
        CallNotice.Text = callNotice ?? (status.Registration == SipRegistrationState.Failed ? null : status.Message)
            ?? (idle ? idleNotice : "");
    }

    private async void Connection_Click(object sender, RoutedEventArgs e)
    {
        var registration = engine.Status.Registration;
        if (registration is SipRegistrationState.Registering or SipRegistrationState.Registered)
        {
            await RunOperationAsync(engine.StopAsync, accountOperation: true);
            return;
        }

        var account = new SipAccount(
            ServerInput.Text.Trim(), UsernameInput.Text.Trim(), PasswordInput.Password,
            AuthUsernameInput.Text.Trim() is { Length: > 0 } authUsername ? authUsername : null,
            (SipTransport)TransportInput.SelectedIndex);
        var rememberPassword = RememberPasswordInput.IsChecked == true;
        await RunOperationAsync(async () =>
        {
            await engine.RegisterAsync(account);
            try
            {
                AccountSettingsStore.Save(account, rememberPassword);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                accountNotice = "The SIP account could not be saved on this PC.";
            }
        }, accountOperation: true);
    }

    private async void Dial_Click(object sender, RoutedEventArgs e) => await DialAsync();

    private void DialPad_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { Content: string key } || !DestinationInput.IsEnabled ||
            DestinationInput.Text.Length - DestinationInput.SelectionLength + key.Length > DestinationInput.MaxLength)
            return;

        int nextPosition = DestinationInput.SelectionStart + key.Length;
        DestinationInput.SelectedText = key;
        DestinationInput.Select(nextPosition, 0);
    }

    private async void Destination_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DialButton.IsEnabled)
        {
            e.Handled = true;
            await DialAsync();
        }
    }

    private void Destination_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (EndButton is not null)
        {
            callNotice = null;
            RenderStatus();
        }
    }

    private Task DialAsync() => RunOperationAsync(() => engine.DialAsync(DestinationInput.Text.Trim()));

    private void LoadCallHistory()
    {
        try
        {
            ShowCallHistory(phoneData.LoadHistory());
        }
        catch (Exception ex) when (IsPhoneStoreError(ex))
        {
            HistoryEmptyText.Visibility = Visibility.Collapsed;
            HistoryNotice.Text = "Call history could not be loaded.";
        }
    }

    private void SaveCallHistory(CallHistoryEntry entry)
    {
        try
        {
            ShowCallHistory(phoneData.AppendCall(entry));
            HistoryNotice.Text = "";
        }
        catch (Exception ex) when (IsPhoneStoreError(ex))
        {
            HistoryNotice.Text = "A recent call could not be saved.";
        }
    }

    private void ShowCallHistory(CallHistoryEntry[] entries)
    {
        var selected = CallHistoryList.SelectedItem as CallHistoryEntry;
        CallHistoryList.ItemsSource = entries;
        CallHistoryList.SelectedItem = entries.FirstOrDefault(entry => entry.Id == selected?.Id);
        HistoryEmptyText.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CallHistorySelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        HistoryDialButton.IsEnabled = CallHistoryList.SelectedItem is CallHistoryEntry { Destination.Length: > 0 };
    }

    private void HistoryDial_Click(object sender, RoutedEventArgs e)
    {
        if (CallHistoryList.SelectedItem is CallHistoryEntry { Destination: { Length: > 0 } destination })
            OpenDialer(destination);
    }

    private void LoadContacts()
    {
        try
        {
            var selected = ContactsList.SelectedItem as SipContact;
            ShowContacts(phoneData.LoadContacts(), selected?.Id);
        }
        catch (Exception ex) when (IsPhoneStoreError(ex))
        {
            ContactsEmptyText.Visibility = Visibility.Collapsed;
            ContactsNotice.Text = "Contacts could not be loaded.";
        }
    }

    private void ShowContacts(SipContact[] contacts, Guid? selected = null)
    {
        ContactsList.ItemsSource = contacts;
        ContactsList.SelectedItem = contacts.FirstOrDefault(contact => contact.Id == selected);
        ContactsEmptyText.Visibility = contacts.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ContactsSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        bool selected = ContactsList.SelectedItem is SipContact;
        ContactDialButton.IsEnabled = selected;
        ContactEditButton.IsEnabled = selected;
        ContactDeleteButton.IsEnabled = selected;
    }

    private void ContactDial_Click(object sender, RoutedEventArgs e)
    {
        if (ContactsList.SelectedItem is SipContact contact)
            OpenDialer(contact.Destination);
    }

    private void OpenDialer(string destination)
    {
        ShowPage(Page.Dialer);
        DestinationInput.Text = destination;
        if (DestinationInput.IsEnabled)
        {
            DestinationInput.CaretIndex = destination.Length;
            DestinationInput.Focus();
        }
        else
        {
            SettingsButton.Focus();
        }
    }

    private void AddContact_Click(object sender, RoutedEventArgs e) => OpenContactEditor(null);

    private void EditContact_Click(object sender, RoutedEventArgs e)
    {
        if (ContactsList.SelectedItem is SipContact contact)
            OpenContactEditor(contact);
    }

    private void OpenContactEditor(SipContact? contact)
    {
        editingContactId = contact?.Id;
        ContactNameInput.Text = contact?.Name ?? "";
        ContactDestinationInput.Text = contact?.Destination ?? "";
        ContactsNotice.Text = "";
        ContactEditor.Visibility = Visibility.Visible;
        ContactNameInput.Focus();
    }

    private void SaveContact_Click(object sender, RoutedEventArgs e)
    {
        string name = ContactNameInput.Text.Trim();
        string destination = ContactDestinationInput.Text.Trim();
        if (name.Length == 0)
        {
            ContactsNotice.Text = "Enter a contact name.";
            ContactNameInput.Focus();
            return;
        }

        try
        {
            // Validate the syntax without requiring a connected account.
            SipAccount.DialAddress(destination, "example.invalid", SipTransport.Udp);
            var contact = new SipContact(editingContactId ?? Guid.NewGuid(), name, destination);
            ShowContacts(phoneData.SaveContact(contact), contact.Id);
            CloseContactEditor();
        }
        catch (ArgumentException ex)
        {
            ContactsNotice.Text = ex.Message;
            ContactDestinationInput.Focus();
        }
        catch (Exception ex) when (IsPhoneStoreError(ex))
        {
            ContactsNotice.Text = "The contact could not be saved.";
        }
    }

    private void CancelContactEdit_Click(object sender, RoutedEventArgs e) => CloseContactEditor();

    private void CloseContactEditor()
    {
        editingContactId = null;
        ContactNameInput.Clear();
        ContactDestinationInput.Clear();
        ContactEditor.Visibility = Visibility.Collapsed;
        ContactsNotice.Text = "";
        ContactsList.Focus();
    }

    private void DeleteContact_Click(object sender, RoutedEventArgs e)
    {
        if (ContactsList.SelectedItem is not SipContact contact ||
            MessageBox.Show(this, $"Delete {contact.Name} from contacts?", "Delete contact",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            ShowContacts(phoneData.RemoveContact(contact.Id));
            if (editingContactId == contact.Id)
                CloseContactEditor();
            ContactsNotice.Text = "";
        }
        catch (Exception ex) when (IsPhoneStoreError(ex))
        {
            ContactsNotice.Text = "The contact could not be deleted.";
        }
    }

    private static bool IsPhoneStoreError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException;

    private async void Answer_Click(object sender, RoutedEventArgs e) => await RunOperationAsync(engine.AnswerAsync);

    private async void End_Click(object sender, RoutedEventArgs e) => await RunOperationAsync(engine.HangUpAsync);

    private async Task RunOperationAsync(Func<Task> operation, bool accountOperation = false)
    {
        if (busy || closing)
            return;

        busy = true;
        callNotice = null;
        if (accountOperation)
            accountNotice = null;
        RenderStatus();
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            var message = ex is ArgumentException or InvalidOperationException
                ? ex.Message
                : "The SIP operation could not finish. Try again.";
            if (accountOperation)
                accountNotice = message;
            else
                callNotice = message;
        }
        finally
        {
            busy = false;
            RenderStatus();
        }
    }

    private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (readyToClose)
            return;

        e.Cancel = true;
        if (closing)
            return;

        closing = true;
        UpdateCallTimer(SipCallState.Idle, 0);
        RenderStatus();
        engine.StatusChanged -= Engine_StatusChanged;
        await Task.Yield();
        try
        {
            await engine.DisposeAsync();
        }
        finally
        {
            if (historyTracker.Finish() is { } completed)
                SaveCallHistory(completed);
            readyToClose = true;
            Close();
        }
    }
}
