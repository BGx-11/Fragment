using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Fragment
{
    internal sealed partial class Desk
    {
        readonly DispatcherTimer revealTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        Action<string, bool> zipSubmit;
        string openKey;
        bool IsLockedZip
        {
            get { return archive != null && archive.Data.Locked && String.Equals(archive.Data.Format, "zip", StringComparison.OrdinalIgnoreCase); }
        }

        void SetupPasswords()
        {
            Get<PasswordBox>("Password").PasswordChanged += (s,e) =>
            {
                if (Prompting)
                    using (var field = Get<PasswordBox>("Password").SecurePassword)
                        Btn("Confirm").IsEnabled = field.Length > 0;
            };
            Click("Passwords", ManagePasswords);
            Click("Unlock", () =>
            {
                if (!IsLockedZip) return;
                if (secret == null) ZipPrompt(false, false);
                else { secret = openKey = null; UpdateLock(); }
            });
            Click("UseSaved", () =>
            {
                var use = zipSubmit;
                if (use == null) return;
                Hide();
                use(null, false);
            });
            Click("HintPassword", () =>
            {
                bool visible = Get<TextBlock>("RecoveryHint").IsVisible;
                Show("RecoveryHint", !visible);
                Btn("HintPassword").Content = visible ? "Forgot password?" : "Hide help";
            });
            Click("RevealSecret", () =>
            {
                if (revealTimer.IsEnabled) { Mask(); return; }
                var entry = Get<ListBox>("SavedEntries").SelectedItem as SavedZip;
                if (entry == null) return;
                try
                {
                    Label("Revealed").Text = ZipPasswords.Recover(entry.Key);
                    Btn("RevealSecret").Content = "Hide";
                    revealTimer.Start();
                }
                catch (Exception e) { Mask(); Error(e); }
            });
            Click("ForgetSecret", ForgetPassword);
            Get<ListBox>("SavedEntries").SelectionChanged += (s,e) => Mask();
            revealTimer.Tick += (s,e) => Mask();
            Window.Deactivated += (s,e) => Mask();
            Window.Closed += (s,e) => Mask();
        }

        void Mask()
        {
            revealTimer.Stop();
            Label("Revealed").Text = "••••••••••••";
            Btn("RevealSecret").Content = "Show for 10s";
        }

        void ResetPasswordUi()
        {
            Mask();
            zipSubmit = null;
            Btn("Confirm").IsEnabled = true;
            Show("PasswordPanel", false);
            Show("SavedPanel", false);
            Show("RecoveryHint", false);
            Get<PasswordBox>("Password").Clear();
            Get<CheckBox>("Remember").IsChecked = false;
        }

        void BeginPasswordEntry(bool zip)
        {
            Show("PasswordPanel", true);
            Show("ZipOptions", zip);
            Btn("Confirm").IsEnabled = false;
            Get<ScrollViewer>("DetailBox").MaxHeight = zip ? 64 : 120;
        }

        void UpdateLock()
        {
            Show("Unlock", IsLockedZip);
            Btn("Unlock").Content = secret == null ? "Unlock ZIP" : "Lock ZIP";
            Btn("Unlock").ToolTip = secret == null ? "Verify a ZIP password or use one you saved" : "Clear the password from this session";
            Show("LockBadge", archive != null && (archive.Data.Locked || secret != null));
            Label("LockIcon").Text = secret == null ? "\uE72E" : "\uE785";
            Label("LockStatus").Text = secret == null ? "Locked" : openKey != null ? "Saved" : "Unlocked";
        }

        void ManagePasswords()
        {
            try
            {
                var entries = ZipPasswords.Entries();
                bool any = entries.Count > 0;
                Popup("Saved ZIP passwords", any
                    ? "Anyone using this Windows account can reveal a password here."
                    : "No ZIP passwords saved yet. Open a locked ZIP, choose Unlock ZIP and tick Remember after verification. You can come back here to see it later.",
                    "Done");
                if (!any) return;
                var list = Get<ListBox>("SavedEntries");
                list.ItemsSource = entries;
                list.SelectedIndex = 0;
                Show("SavedPanel", true);
                Show("ForgetSecret", true);
                list.Focus();
            }
            catch (Exception e) { Error(e); }
        }

        void ForgetPassword()
        {
            var entry = Get<ListBox>("SavedEntries").SelectedItem as SavedZip;
            if (entry == null) return;
            Mask();
            Popup("Forget this password?", entry.Name + "\n\nThis removes the saved password from Fragment. You’ll need to enter it again to open the ZIP.",
                "Forget", p =>
                {
                    try
                    {
                        ZipPasswords.Forget(entry);
                        if (IsLockedZip && openKey == entry.Key)
                        {
                            secret = openKey = null;
                            UpdateLock();
                        }
                        ManagePasswords();
                    }
                    catch (Exception e) { Error(e); }
                }, "Cancel", ManagePasswords);
            Btn("Back").Focus();
        }

        void ZipPrompt(bool extract, bool test, string warning = null)
        {
            if (!IsLockedZip) return;
            bool available = ZipPasswords.HasEntries();
            string header = Path.GetFileName(archive.Set.First);
            Popup("Password required", warning ?? header,
                extract ? "Unlock & continue" : test ? "Test archive" : "Unlock ZIP", null, "Cancel");
            BeginPasswordEntry(true);
            Show("UseSaved", available);
            Btn("HintPassword").Content = "Forgot password?";
            Label("RecoveryHint").Text = "Only previously saved passwords can be retrieved. Check your password manager or ask the person who sent you the ZIP.";
            zipSubmit = (p, remember) => CheckZipPassword(p, remember, extract, test);
            Get<PasswordBox>("Password").Focus();
        }

        async void CheckZipPassword(string entered, bool remember, bool extract, bool test)
        {
            if (!IsLockedZip || Busy) return;
            // Ordinary extraction already checks the selected data as it writes.
            if (extract && entered != null && !remember && Get<CheckBox>("SaveSpace").IsChecked != true)
            {
                ProcessArchive(true, entered);
                return;
            }
            var current = archive;
            bool recover = entered == null;
            string key = null;
            await Run(recover ? "Finding the saved password" : "Verifying password", Path.GetFileName(current.Set.First),
                (token, report) =>
                {
                    string pass = entered;
                    if (recover)
                    {
                        key = ZipPasswords.Identify(current.Set, token, n => report(extract ? n : n / 2));
                        pass = ZipPasswords.Recover(key);
                    }
                    if (!recover || !extract)
                        current.Verify(pass, token, n => report(recover ? 50 + n / 2 : remember ? n / 2 : n));
                    token.ThrowIfCancellationRequested();
                    if (remember)
                    {
                        key = ZipPasswords.Identify(current.Set, token, n => report(50 + n / 2));
                        token.ThrowIfCancellationRequested();
                        ZipPasswords.SaveVerified(key, current.Set.First, pass);
                    }
                    return pass;
                }, pass =>
                {
                    secret = pass;
                    openKey = key;
                    UpdateLock();
                    if (extract && !quitting) Window.Dispatcher.BeginInvoke(new Action(() => ProcessArchive(true)));
                    else if (test) Popup("Archive test passed", "The password worked and every file passed its check." +
                        (remember ? "\n\nThe password is saved under Passwords." : ""));
                    else Btn("Extract").Focus();
                }, null,
                message => ZipPrompt(extract, test, message));
        }
    }
}
