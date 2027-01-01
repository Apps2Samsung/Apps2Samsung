using Avalonia;
using Apps2Samsung.Styles;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Apps2Samsung.Certificate;
using Apps2Samsung.Helpers;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Extensions;
using System;
using System.Linq;
using System.Threading.Tasks;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using Apps2Samsung.Models;
using Apps2Samsung.ViewModels;
using Apps2Samsung.Views;

namespace Apps2Samsung.Services
{
    public class DialogService : IDialogService
    {
        private static IBrush GetThemeBrush(string resourceKey, bool isDarkMode)
        {
            var themeVariant = isDarkMode ? ThemeVariant.Dark : ThemeVariant.Light;
            if (Application.Current?.TryFindResource(resourceKey, themeVariant, out var resource) == true && resource is IBrush brush)
            {
                return brush;
            }
            // Ultimate fallback
            return resourceKey.Contains("Background")
                ? (isDarkMode ? Brushes.Black : Brushes.White)
                : (isDarkMode ? Brushes.White : Brushes.Black);
        }

        private Window? GetMainWindow()
        {
            if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                foreach (var w in desktop.Windows)
                {
                    if (w.IsActive) return w;
                }
                return desktop.MainWindow;
            }

            return null;
        }

        private Window CreateStyledDialog(
            string title,
            Control content,
            bool showButtons = false,
            TaskCompletionSource<bool>? tcs = null,
            string yesText = "Yes",
            string noText = "No",
            Action<Button, Button>? onButtonsCreated = null,
            string? closeText = null,
            bool destructive = false)
        {
            // Get theme from AppSettings
            var isDarkMode = AppSettings.Default.DarkMode;

            var dialog = new Window
            {
                Title = title,
                Width = 420, // max width
                MinWidth = 300,
                MaxWidth = 600,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                CornerRadius = new CornerRadius(12),
                SizeToContent = SizeToContent.Height, // dynamic height
                RequestedThemeVariant = isDarkMode ? ThemeVariant.Dark : ThemeVariant.Light
            };

            // Apply FluentTheme
            dialog.Styles.Add(new StyleInclude(new Uri("avares://Apps2Samsung"))
            {
                Source = new Uri("avares://Avalonia.Themes.Fluent/FluentTheme.xaml")
            });

            // Get colors from theme resources (same as main UI)
            var backgroundBrush = GetThemeBrush("SystemControlBackgroundAltHighBrush", isDarkMode);
            var foregroundBrush = GetThemeBrush("SystemControlForegroundBaseHighBrush", isDarkMode);
            dialog.Background = backgroundBrush;

            var mainPanel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Spacing = 10,
                Margin = new Thickness(20)
            };

            mainPanel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 18,
                FontWeight = FontWeight.Bold,
                Foreground = foregroundBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10)
            });

            // Wrap content in ScrollViewer to handle long messages
            var scrollViewer = new ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                MaxHeight = 400 // max height before scroll appears
            };

            mainPanel.Children.Add(scrollViewer);

            if (showButtons && tcs != null)
            {
                var buttons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Spacing = 10,
                    Margin = new Thickness(0, 15, 0, 0)
                };

                // Sized to the label (#1124): a fixed 90 px cut "Deinstallieren" and "Leave them out".
                // Enter takes the answer, Escape declines; a destructive answer (uninstall, forget,
                // remove) is drawn as danger and is not the Enter default.
                var yesButton = new Button
                {
                    Content = yesText,
                    MinWidth = 90,
                    Height = 35,
                    Padding = new Thickness(16, 0),
                    Background = DesignTheme.Brush(destructive ? "Bad" : "Accent"),
                    Foreground = DesignTheme.Brush("OnAccent"),
                    CornerRadius = new CornerRadius(8),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    IsDefault = !destructive
                };

                var noButton = new Button
                {
                    Content = noText,
                    MinWidth = 90,
                    Height = 35,
                    Padding = new Thickness(16, 0),
                    Background = DesignTheme.Brush("Muted"),
                    Foreground = DesignTheme.Brush("OnAccent"),
                    CornerRadius = new CornerRadius(8),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    IsCancel = true
                };

                // Click is raised while the PointerReleased that caused it is still being routed. Closing
                // the window synchronously here disposes its PlatformImpl mid-route, and the rest of that
                // input event then lands on a dead window ("[Control] PlatformImpl is null, couldn't
                // handle input"). Let the event finish first, then close.
                yesButton.Click += (_, _) => { tcs.TrySetResult(true); Dispatcher.UIThread.Post(dialog.Close); };
                noButton.Click += (_, _) => { tcs.TrySetResult(false); Dispatcher.UIThread.Post(dialog.Close); };
                // The title bar's X (or Alt+F4) is a "no": without this the caller waited forever and
                // its command stayed running, so its button stayed disabled (#1124).
                dialog.Closed += (_, _) => tcs.TrySetResult(false);

                buttons.Children.Add(yesButton);
                buttons.Children.Add(noButton);

                mainPanel.Children.Add(buttons);

                // Lets a caller keep hold of the buttons (e.g. to gate "Install now" on a countdown)
                // instead of hunting for them in the visual tree by their label.
                onButtonsCreated?.Invoke(yesButton, noButton);
            }
            else if (closeText != null)
            {
                // A message or an error: one button that Enter and Escape both press (#1124). These
                // used to have no button at all, the title bar's X was the only way out.
                var closeButton = new Button
                {
                    Content = closeText,
                    MinWidth = 90,
                    Height = 35,
                    Padding = new Thickness(16, 0),
                    Margin = new Thickness(0, 15, 0, 0),
                    Background = DesignTheme.Brush("Accent"),
                    Foreground = DesignTheme.Brush("OnAccent"),
                    CornerRadius = new CornerRadius(8),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    IsDefault = true,
                    IsCancel = true
                };
                closeButton.Click += (_, _) => Dispatcher.UIThread.Post(dialog.Close);
                mainPanel.Children.Add(closeButton);
            }

            dialog.Content = mainPanel;
            return dialog;
        }

        public async Task ShowMessageAsync(string title, string message)
        {
            var window = GetMainWindow();
            var isDarkMode = AppSettings.Default.DarkMode;
            var foregroundBrush = GetThemeBrush("SystemControlForegroundBaseHighBrush", isDarkMode);

            var dialog = CreateStyledDialog(title, new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Foreground = foregroundBrush,
                FontSize = 14,
                Margin = new Thickness(0, 5, 0, 0)
            }, closeText: "lblOk".Localized());

            if (window != null)
                await dialog.ShowDialog(window);
        }

        public async Task ShowErrorAsync(string message)
        {
            var window = GetMainWindow();
            // The title says it is an error; the text itself is read in the normal ink, a long
            // message in saturated red was hard to read in both themes (#1124).
            var foregroundBrush = GetThemeBrush("SystemControlForegroundBaseHighBrush", AppSettings.Default.DarkMode);
            Control contentControl;
            
            var logIndex = message.IndexOf("\n[Log written to:");
            if (logIndex >= 0)
            {
                var mainMessage = message.Substring(0, logIndex).Trim();
                var logMessage = message.Substring(logIndex).Trim();

                var stackPanel = new StackPanel { Spacing = 5, Orientation = Orientation.Vertical };
                
                stackPanel.Children.Add(new TextBlock
                {
                    Text = mainMessage,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = foregroundBrush,
                    FontSize = 14,
                    Margin = new Thickness(0, 5, 0, 0)
                });

                var buttonContent = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6
                };
                buttonContent.Children.Add(new FluentAvalonia.UI.Controls.SymbolIcon 
                { 
                    Symbol = FluentAvalonia.UI.Controls.Symbol.Folder, 
                    Width = 16, 
                    Height = 16 
                });
                buttonContent.Children.Add(new TextBlock 
                { 
                    Text = "lblOpenLogsFolder".Localized(),
                    FontWeight = FontWeight.Bold
                });

                var openLogsButton = new Button
                {
                    Content = buttonContent,
                    Background = DesignTheme.Brush("Accent"),
                    Foreground = DesignTheme.Brush("OnAccent"),
                    Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                    CornerRadius = new CornerRadius(6),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 15, 0, 15),
                    Padding = new Thickness(10, 6)
                };

                openLogsButton.Click += (_, _) =>
                {
                    try
                    {
                        var logFolder = Apps2Samsung.Diagnostics.FileLog.DefaultLogDirectory;
                        Directory.CreateDirectory(logFolder);

                        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                        {
                            Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{logFolder}\"", UseShellExecute = true });
                        }
                        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                        {
                            Process.Start(new ProcessStartInfo { FileName = "open", Arguments = $"\"{logFolder}\"", UseShellExecute = false });
                        }
                        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                        {
                            Process.Start(new ProcessStartInfo { FileName = "xdg-open", Arguments = $"\"{logFolder}\"", UseShellExecute = false });
                        }
                        else
                        {
                            Process.Start(new ProcessStartInfo { FileName = logFolder, UseShellExecute = true });
                        }
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine($"Failed to open Logs folder: {ex}");
                    }
                };

                stackPanel.Children.Add(openLogsButton);
                
                stackPanel.Children.Add(new TextBlock
                {
                    Text = logMessage,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = foregroundBrush,
                    FontSize = 14,
                    Margin = new Thickness(0, 5, 0, 0)
                });

                contentControl = stackPanel;
            }
            else
            {
                contentControl = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = foregroundBrush,
                    FontSize = 14,
                    Margin = new Thickness(0, 5, 0, 0)
                };
            }

            // Every error offers the debug log right here: a report needs it, and it was only to be
            // found under Settings. The button closes this dialog and opens the log viewer, which
            // reads, filters, copies and opens the folder.
            var viewLogButton = new Button
            {
                Content = "lblViewDebugLog".Localized(),
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 14, 0, 0),
                Padding = new Thickness(10, 6)
            };
            var withLog = new StackPanel { Orientation = Orientation.Vertical };
            withLog.Children.Add(contentControl);
            withLog.Children.Add(viewLogButton);

            var dialog = CreateStyledDialog("lblErrorTitle".Localized(), withLog, closeText: "btn_Close".Localized());
            viewLogButton.Click += (_, _) =>
            {
                dialog.Close();
                _ = ShowLogViewerAsync();
            };

            if (window != null)
                await dialog.ShowDialog(window);
        }

        // The defaults have to be compile-time constants, so they are empty here and filled in
        // from the catalog below, otherwise an unlocalized "Yes"/"No" would ship.
        public async Task<bool> ShowConfirmationAsync(string title, string message, string? yesText = null, string? noText = null, Window? owner = null, bool destructive = false)
        {
            yesText ??= "keyYes".Localized();
            noText ??= "keyNo".Localized();
            var window = owner ?? GetMainWindow();
            var tcs = new TaskCompletionSource<bool>();
            var isDarkMode = AppSettings.Default.DarkMode;
            var foregroundBrush = GetThemeBrush("SystemControlForegroundBaseHighBrush", isDarkMode);

            var dialog = CreateStyledDialog(title, new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Foreground = foregroundBrush,
                FontSize = 14,
                Margin = new Thickness(0, 5, 0, 0)
            }, showButtons: true, tcs: tcs, yesText: yesText, noText: noText, destructive: destructive);

            if (window == null)
                return false;
            await dialog.ShowDialog(window);

            return await tcs.Task;
        }

        // The confirmation dialog with a third button. There a closed window counts as the second
        // answer; here the second answer is a real choice (install somewhere else), so only a press
        // on one of the two answers counts and everything else is a cancel.
        public async Task<bool?> ShowChoiceAsync(string title, string message, string firstText, string secondText, string cancelText)
        {
            var window = GetMainWindow();
            if (window == null)
                return null;

            var tcs = new TaskCompletionSource<bool>();
            var isDarkMode = AppSettings.Default.DarkMode;
            var foregroundBrush = GetThemeBrush("SystemControlForegroundBaseHighBrush", isDarkMode);
            bool? choice = null;

            Window? dialog = null;
            dialog = CreateStyledDialog(title, new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Foreground = foregroundBrush,
                FontSize = 14,
                Margin = new Thickness(0, 5, 0, 0)
            }, showButtons: true, tcs: tcs, yesText: firstText, noText: secondText, onButtonsCreated: (first, second) =>
            {
                first.Click += (_, _) => choice = true;
                second.Click += (_, _) => choice = false;
                // Escape belongs to Cancel here, not to the second answer.
                second.IsCancel = false;

                var cancelButton = new Button
                {
                    Content = cancelText,
                    MinWidth = 90,
                    Height = 35,
                    Padding = new Thickness(16, 0),
                    Background = Brushes.Transparent,
                    Foreground = foregroundBrush,
                    BorderBrush = DesignTheme.Brush("Muted"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    IsCancel = true
                };
                cancelButton.Click += (_, _) => Dispatcher.UIThread.Post(() => dialog?.Close());
                if (first.Parent is Panel buttons)
                    buttons.Children.Add(cancelButton);
            });

            await dialog.ShowDialog(window);
            return choice;
        }

        public Task<(AuthorityChoice Choice, bool WithEnded)> ShowAuthoritiesEndedAsync(
            Apps2Samsung.Certificate.AuthoritySet set, DateTimeOffset endedAt, string? tvName, bool offerSamsung,
            Func<Task<(Apps2Samsung.Certificate.AuthorityRefresh Result, string? Detail)>>? download, string? nothingToFetchBody = null) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return (AuthorityChoice.Stop, false);
                var dialog = new AuthorityEndedWindow(set, endedAt, tvName, offerSamsung, download, Localize, nothingToFetchBody);
                // Closed with the window's X or Escape: the same as Stop.
                var choice = await dialog.ShowDialog<AuthorityChoice?>(window) ?? AuthorityChoice.Stop;
                return (choice, choice == AuthorityChoice.Continue && dialog.WentOnWithEnded);
            });

        public Task<bool> ShowCertificateCountdownAsync(DateTime validFromLocal) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return false;
                return await new CertificateWaitWindow(validFromLocal, Localize).ShowDialog<bool>(window);
            });

        public Task<CertificateSheet?> OpenCertificateSheetAsync(string tvName, CertificatePrivilegeLevel level, string? tvDuid = null) =>
            Dispatcher.UIThread.InvokeAsync(() =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return (CertificateSheet?)null;
                var sheet = new CertificateWindow(tvName, level, Localize, this, tvDuid);
                // Not awaited: the sheet stays up while the certificate is made and closes itself.
                _ = sheet.ShowDialog(window);
                return new CertificateSheet(sheet);
            }).GetTask();

        public Task<CertificateSheet?> OpenTizenCertificateSheetAsync(string? tvName, TizenDistributorLevel level) =>
            Dispatcher.UIThread.InvokeAsync(() =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return (CertificateSheet?)null;
                var sheet = new CertificateWindow(tvName, level, Localize, this);
                _ = sheet.ShowDialog(window);
                return new CertificateSheet(sheet);
            }).GetTask();

        public Task<bool> ShowTizenCertificateRefusedAsync(string tvName, TizenDistributorLevel level, string profileName, string? reason, DateTime? validUntil) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return false;
                var sheet = new CertificateWindow(tvName, level, Localize, this);
                sheet.ShowRefused(profileName, reason, validUntil);
                await sheet.ShowDialog(window);
                return sheet.SamsungInstead;
            });

        public Task ShowAccountEmailMissingAsync() =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window != null)
                    await new AccountEmailWindow(Localize).ShowDialog(window);
            });

        public Task ShowContributeAppAsync() =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window != null)
                    await new ContributeAppWindow(Localize).ShowDialog(window);
            });

        public Task<Apps2Samsung.Catalog.UserSource?> ShowAddUserSourceAsync(System.Collections.Generic.IReadOnlyList<Apps2Samsung.Catalog.UserSource> existing, string? fromLink = null) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return null;
                return await new UserSourceWindow(Localize, existing, ProbeRepository, fromLink: fromLink).ShowDialog<Apps2Samsung.Catalog.UserSource?>(window);
            });

        // ---- install links (#1066) ----

        public Task<GitHubRelease?> ShowLinkSourcePickerAsync(string title, string message,
            IReadOnlyList<(GitHubRelease Release, string Label, string Detail)> choices, string cancelText) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return null;
                GitHubRelease? picked = null;
                var panel = new StackPanel { Spacing = 8 };
                panel.Children.Add(LinkText(message));
                var buttons = new List<(Button Button, GitHubRelease Release)>();
                foreach (var choice in choices)
                {
                    var content = new StackPanel { Spacing = 2 };
                    content.Children.Add(new TextBlock { Text = choice.Label, FontWeight = FontWeight.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap });
                    content.Children.Add(new TextBlock { Text = choice.Detail, FontSize = 12, Foreground = DesignTheme.Brush("Muted"), TextWrapping = TextWrapping.Wrap });
                    var button = new Button
                    {
                        Content = content,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(14, 10),
                        CornerRadius = new CornerRadius(10),
                    };
                    buttons.Add((button, choice.Release));
                    panel.Children.Add(button);
                }
                var cancel = LinkButton(cancelText, primary: false);
                cancel.HorizontalAlignment = HorizontalAlignment.Right;
                panel.Children.Add(cancel);
                var dialog = CreateStyledDialog(title, panel);
                foreach (var (button, release) in buttons)
                    button.Click += (_, _) => { picked = release; Dispatcher.UIThread.Post(dialog.Close); };
                cancel.IsCancel = true;
                cancel.Click += (_, _) => Dispatcher.UIThread.Post(dialog.Close);
                await dialog.ShowDialog(window);
                return picked;
            });

        public Task<bool> ShowLinkProblemAsync(string title, string message, string actionText, string closeText) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return false;
                var act = false;
                var panel = new StackPanel { Spacing = 14 };
                panel.Children.Add(LinkText(message));
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
                var close = LinkButton(closeText, primary: false);
                var action = LinkButton(actionText, primary: true);
                row.Children.Add(close);
                row.Children.Add(action);
                panel.Children.Add(row);
                var dialog = CreateStyledDialog(title, panel);
                close.IsCancel = true;
                action.IsDefault = true;
                close.Click += (_, _) => Dispatcher.UIThread.Post(dialog.Close);
                action.Click += (_, _) => { act = true; Dispatcher.UIThread.Post(dialog.Close); };
                await dialog.ShowDialog(window);
                return act;
            });

        // ---- builds of a pull request (#1192) ----

        public Task<Apps2Samsung.Catalog.PullRequestArtifact?> ShowPullRequestBuildAsync(Apps2Samsung.Catalog.PullRequestBuild build) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null || build.Artifacts.Count == 0)
                    return null;
                Apps2Samsung.Catalog.PullRequestArtifact? picked = null;
                var panel = new StackPanel { Spacing = 14 };

                var rows = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 16, RowSpacing = 8 };
                void Row(string label, string value)
                {
                    var index = rows.RowDefinitions.Count;
                    rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    var name = new TextBlock { Text = label, FontSize = 13, Foreground = DesignTheme.Brush("Muted") };
                    var text = new TextBlock { Text = value, FontSize = 13, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Right, TextAlignment = TextAlignment.Right };
                    Grid.SetRow(name, index);
                    Grid.SetRow(text, index);
                    Grid.SetColumn(text, 1);
                    rows.Children.Add(name);
                    rows.Children.Add(text);
                }
                Row("lblPrBuildRepository".Localized(), build.PullRequest.Repo);
                Row("lblPrBuildPullRequest".Localized(), $"#{build.PullRequest.Number} {build.Title}".Trim());
                Row("lblPrBuildAuthor".Localized(), build.Author ?? "?");
                Row("lblPrBuildCommit".Localized(), build.BuiltAt is { } at
                    ? $"{build.ShortSha}, {at.LocalDateTime:g}"
                    : build.ShortSha ?? "?");
                panel.Children.Add(new Border
                {
                    Background = DesignTheme.Brush("Surface2"),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 12),
                    Child = rows,
                });

                // More than one file in the build: which one. The one whose name says "TV package" is first.
                ComboBox? files = null;
                if (build.Artifacts.Count > 1)
                {
                    files = new ComboBox
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        ItemsSource = build.Artifacts.Select(a => a.Name).ToList(),
                        SelectedIndex = 0,
                    };
                    var choose = new StackPanel { Spacing = 6 };
                    choose.Children.Add(new TextBlock { Text = "lblPrBuildFile".Localized(), FontSize = 13, Foreground = DesignTheme.Brush("Muted") });
                    choose.Children.Add(files);
                    panel.Children.Add(choose);
                }

                panel.Children.Add(new Border
                {
                    Background = DesignTheme.Brush("WarnSoft"),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 12),
                    Child = new TextBlock
                    {
                        Text = (build.State == "merged" ? "lblPrBuildWarningMerged" : "lblPrBuildWarning").Localized(),
                        FontSize = 13,
                        TextWrapping = TextWrapping.Wrap,
                    },
                });

                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
                var cancel = LinkButton("lblCancel".Localized(), primary: false);
                var use = LinkButton("lblPrBuildUse".Localized(), primary: true);
                row.Children.Add(cancel);
                row.Children.Add(use);
                panel.Children.Add(row);
                var dialog = CreateStyledDialog("lblPrBuildTitle".Localized(), panel);
                cancel.IsCancel = true;
                cancel.Click += (_, _) => Dispatcher.UIThread.Post(dialog.Close);
                use.Click += (_, _) =>
                {
                    var index = files?.SelectedIndex ?? 0;
                    picked = build.Artifacts[index < 0 ? 0 : index];
                    Dispatcher.UIThread.Post(dialog.Close);
                };
                await dialog.ShowDialog(window);
                return picked;
            });

        public Task<string?> ShowGitHubTokenPromptAsync() =>
            AskForTextAsync("lblGitHubSignInTitle".Localized(), "lblGitHubSignInBody".Localized(), "ghp_xxxxxxxxxxxxxxxxxxxx",
                "lblGitHubSignInSave".Localized(), secret: true, linkText: "lblGitHubSignInCreate".Localized(), linkUrl: "https://github.com/settings/tokens");

        public async Task<string?> ShowGitHubSignInAsync(System.Net.Http.HttpClient http)
        {
            var flow = new Apps2Samsung.Catalog.GitHubDeviceFlow(http);
            if (!flow.IsConfigured)
                return await ShowGitHubTokenPromptAsync();
            var (token, useToken) = await ShowGitHubDeviceFlowAsync(flow);
            return useToken ? await ShowGitHubTokenPromptAsync() : token;
        }

        // The token GitHub handed out, or UseToken when the user would rather paste one.
        private Task<(string? Token, bool UseToken)> ShowGitHubDeviceFlowAsync(Apps2Samsung.Catalog.GitHubDeviceFlow flow) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return ((string?)null, false);
                string? token = null;
                var useToken = false;
                using var cancel = new System.Threading.CancellationTokenSource();

                var panel = new StackPanel { Spacing = 14 };
                var body = LinkText("lblGitHubDeviceBody".Localized());
                panel.Children.Add(body);

                // The code, once GitHub has given one.
                var code = new TextBlock
                {
                    FontSize = 30, FontWeight = FontWeight.SemiBold, FontFamily = new FontFamily("Consolas, Menlo, monospace"),
                    HorizontalAlignment = HorizontalAlignment.Center, LetterSpacing = 2,
                };
                var copy = LinkButton("lblGitHubDeviceCopy".Localized(), primary: false);
                copy.HorizontalAlignment = HorizontalAlignment.Center;
                var codeBox = new Border
                {
                    Background = DesignTheme.Brush("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 16),
                    IsVisible = false,
                    Child = new StackPanel { Spacing = 10, Children = { code, copy } },
                };
                panel.Children.Add(codeBox);
                var status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = DesignTheme.Brush("Muted"), IsVisible = false };
                panel.Children.Add(status);

                var signIn = LinkButton("lblGitHubDeviceSignIn".Localized(), primary: true);
                signIn.HorizontalAlignment = HorizontalAlignment.Stretch;
                signIn.HorizontalContentAlignment = HorizontalAlignment.Center;
                panel.Children.Add(signIn);

                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
                var withToken = LinkButton("lblGitHubDeviceUseToken".Localized(), primary: false);
                var close = LinkButton("lblCancel".Localized(), primary: false);
                row.Children.Add(withToken);
                row.Children.Add(close);
                panel.Children.Add(row);

                var dialog = CreateStyledDialog("lblGitHubDeviceTitle".Localized(), panel);
                close.IsCancel = true;
                close.Click += (_, _) => Dispatcher.UIThread.Post(dialog.Close);
                withToken.Click += (_, _) => { useToken = true; Dispatcher.UIThread.Post(dialog.Close); };
                dialog.Closed += (_, _) => cancel.Cancel();

                string? page = null;
                void OpenPage()
                {
                    if (page is null)
                        return;
                    try { Process.Start(new ProcessStartInfo { FileName = page, UseShellExecute = true }); }
                    catch (Exception ex) { Trace.WriteLine($"[github-sign-in] could not open {page}: {ex.Message}"); }
                }
                copy.Click += async (_, _) =>
                {
                    try
                    {
                        if (dialog.Clipboard is { } clipboard && !string.IsNullOrEmpty(code.Text))
                            await clipboard.SetTextAsync(code.Text);
                    }
                    catch (Exception ex) { Trace.WriteLine($"[github-sign-in] clipboard: {ex.Message}"); }
                };
                signIn.Click += async (_, _) =>
                {
                    // A second click, with the code already on screen: GitHub's page again.
                    if (page is not null)
                    {
                        OpenPage();
                        return;
                    }
                    signIn.IsEnabled = false;
                    status.IsVisible = false;
                    try
                    {
                        var device = await flow.StartAsync(cancel.Token);
                        if (device is null)
                        {
                            status.Text = "lblGitHubDeviceFailed".Localized();
                            status.IsVisible = true;
                            signIn.IsEnabled = true;
                            return;
                        }
                        code.Text = device.UserCode;
                        codeBox.IsVisible = true;
                        body.Text = "lblGitHubDeviceEnter".Localized();
                        status.Text = "lblGitHubDeviceWaiting".Localized();
                        status.IsVisible = true;
                        page = device.VerificationUri;
                        signIn.Content = "lblGitHubDeviceOpen".Localized();
                        signIn.IsEnabled = true;
                        OpenPage();

                        var result = await flow.WaitAsync(device, cancel.Token);
                        if (result.Status == Apps2Samsung.Catalog.GitHubSignInStatus.Ok)
                        {
                            token = result.Token;
                            dialog.Close();
                            return;
                        }
                        // Declined or run out: the same dialog, ready for another try.
                        page = null;
                        codeBox.IsVisible = false;
                        body.Text = "lblGitHubDeviceBody".Localized();
                        signIn.Content = "lblGitHubDeviceSignIn".Localized();
                        status.Text = (result.Status switch
                        {
                            Apps2Samsung.Catalog.GitHubSignInStatus.Denied => "lblGitHubDeviceDenied",
                            Apps2Samsung.Catalog.GitHubSignInStatus.Expired => "lblGitHubDeviceExpired",
                            _ => "lblGitHubDeviceFailed",
                        }).Localized();
                    }
                    catch (OperationCanceledException)
                    {
                        // The dialog was closed while waiting.
                    }
                };
                await dialog.ShowDialog(window);
                return (token, useToken);
            });

        public Task<string?> ShowPullRequestInputAsync() =>
            AskForTextAsync("lblPrInputTitle".Localized(), "lblPrInputBody".Localized(), "https://github.com/owner/app/pull/12",
                "lblPrInputFind".Localized(), secret: false);

        // One line of text and two buttons; null when cancelled or left empty.
        private Task<string?> AskForTextAsync(string title, string message, string watermark, string actionText, bool secret, string? linkText = null, string? linkUrl = null) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return null;
                string? result = null;
                var panel = new StackPanel { Spacing = 14 };
                panel.Children.Add(LinkText(message));
                var box = new TextBox { Watermark = watermark, AcceptsReturn = false };
                if (secret)
                    box.PasswordChar = '*';
                panel.Children.Add(box);
                if (linkText is not null && linkUrl is not null)
                {
                    var link = new Button
                    {
                        Content = linkText,
                        Padding = new Thickness(0),
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Foreground = DesignTheme.Brush("Accent"),
                        Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                    };
                    link.Click += (_, _) =>
                    {
                        try { Process.Start(new ProcessStartInfo { FileName = linkUrl, UseShellExecute = true }); }
                        catch (Exception ex) { Trace.WriteLine($"[dialog] could not open {linkUrl}: {ex.Message}"); }
                    };
                    panel.Children.Add(link);
                }
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
                var cancel = LinkButton("lblCancel".Localized(), primary: false);
                var action = LinkButton(actionText, primary: true);
                row.Children.Add(cancel);
                row.Children.Add(action);
                panel.Children.Add(row);
                var dialog = CreateStyledDialog(title, panel);
                cancel.IsCancel = true;
                action.IsDefault = true;
                cancel.Click += (_, _) => Dispatcher.UIThread.Post(dialog.Close);
                action.Click += (_, _) =>
                {
                    var text = box.Text?.Trim();
                    if (string.IsNullOrEmpty(text))
                        return;
                    result = text;
                    Dispatcher.UIThread.Post(dialog.Close);
                };
                dialog.Opened += (_, _) => box.Focus();
                await dialog.ShowDialog(window);
                return result;
            });

        private static TextBlock LinkText(string text) => new()
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", AppSettings.Default.DarkMode),
        };

        // Sized to the label: these say more than Yes/No.
        private static Button LinkButton(string text, bool primary) => new()
        {
            Content = text,
            MinWidth = 90,
            Height = 35,
            Padding = new Thickness(16, 0),
            Background = DesignTheme.Brush(primary ? "Accent" : "Muted"),
            Foreground = DesignTheme.Brush("OnAccent"),
            CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        public Task<Apps2Samsung.Catalog.UserSource?> ShowReviewRepositoryKeyAsync(Apps2Samsung.Catalog.UserSource source) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return null;
                return await new UserSourceWindow(Localize, System.Array.Empty<Apps2Samsung.Catalog.UserSource>(), ProbeRepository, source)
                    .ShowDialog<Apps2Samsung.Catalog.UserSource?>(window);
            });

        // Reads a signed repository and its key for the approval step (#1018).
        private static System.Threading.Tasks.Task<Apps2Samsung.Catalog.Repositories.RepositoryProbe> ProbeRepository(string url) =>
            Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                .GetRequiredService<Apps2Samsung.Catalog.Repositories.SignedRepositories>(App.Services).ProbeAsync(url);

        public Task<bool> ShowDevModeGuideAsync(
            NetworkDevice device,
            string tvName,
            Func<Task> refresh,
            IReadOnlyCollection<string> localIps,
            string? localIp,
            bool fromInstall) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return false;
                var model = new DevModeGuideViewModel(device, tvName, refresh, localIps, localIp, fromInstall, Localize,
                    async text =>
                    {
                        if (window.Clipboard is { } clipboard)
                            await clipboard.SetTextAsync(text);
                    });
                return await new DevModeGuideWindow(model).ShowDialog<bool>(window);
            });

        public Task ShowLogViewerAsync() =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return;
                var model = new LogViewerViewModel(Apps2Samsung.Diagnostics.FileLog.DefaultLogDirectory, Localize, DesignTheme.Brush);
                // Not modal: it is a reading window, useful next to the app while reproducing a problem.
                new LogViewerWindow(model).Show(window);
                await Task.CompletedTask;
            });

        public Task<IReadOnlyDictionary<string, string>?> ShowUserSettingsAsync(
            string appName, UserSettingsSpec spec, IReadOnlyDictionary<string, string> current) =>
            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var window = GetMainWindow();
                if (window == null)
                    return (IReadOnlyDictionary<string, string>?)null;
                return await new UserSettingsWindow(appName, spec, current, Localize).ShowDialog<IReadOnlyDictionary<string, string>?>(window);
            });

        private static string Localize(string key) => key.Localized();

        public async Task ShowMessageWithLinkAsync(string title, string message, string linkText, string url, string? closeText = null)
        {
            var window = GetMainWindow();
            if (window == null)
                return;

            var isDarkMode = AppSettings.Default.DarkMode;
            var foregroundBrush = GetThemeBrush("SystemControlForegroundBaseHighBrush", isDarkMode);

            var tcs = new TaskCompletionSource<bool>();
            var dialog = CreateStyledDialog(
                title,
                new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = foregroundBrush,
                    FontSize = 14,
                    Margin = new Thickness(0, 5, 0, 0)
                },
                showButtons: true,
                tcs: tcs,
                yesText: linkText,
                noText: closeText ?? "btn_Close".Localized(),
                // The link label is a sentence, not a "Yes", let the button grow to fit it.
                onButtonsCreated: (yes, no) =>
                {
                    yes.Width = double.NaN;
                    yes.MinWidth = 90;
                    yes.Padding = new Thickness(14, 0);
                    no.Width = double.NaN;
                    no.MinWidth = 90;
                    no.Padding = new Thickness(14, 0);
                });

            // Closing via the window chrome never resolves the TCS on its own.
            dialog.Closed += (_, _) => tcs.TrySetResult(false);

            await dialog.ShowDialog(window);

            if (await tcs.Task)
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"Failed to open URL '{url}': {ex}");
                }
            }
        }

        public async Task<string?> PromptForTextAsync(string title, string message, string placeholder)
        {
            var window = GetMainWindow();
            if (window == null)
                return null;

            var isDarkMode = AppSettings.Default.DarkMode;
            var foregroundBrush = GetThemeBrush("SystemControlForegroundBaseHighBrush", isDarkMode);

            var textBox = new TextBox
            {
                Watermark = placeholder,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                FontSize = 14
            };

            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Foreground = foregroundBrush,
                FontSize = 14,
                Margin = new Thickness(0, 5, 0, 0)
            });
            panel.Children.Add(textBox);

            // Reuse the app's styled dialog chrome (same Fluent look as the confirmation/IP prompts),
            // wiring OK/Cancel through a bool TCS and returning the entered text only on OK.
            var tcs = new TaskCompletionSource<bool>();
            var dialog = CreateStyledDialog(title, panel, showButtons: true, tcs: tcs, yesText: "lblRemove".Localized(), noText: "lblCancel".Localized());
            dialog.Opened += (_, _) => textBox.Focus();

            await dialog.ShowDialog(window);

            return await tcs.Task ? textBox.Text : null;
        }
    }
}
