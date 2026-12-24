using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileVault.Core;
using FileVault.ViewModels;
using FileVault.Views;
using FileVault.Windows;

namespace FileVault.Tests;

public static class ScreenApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Uses the real screens, drawn off-screen, with the real API. Pictures are saved in the test folder.</summary>
[Trait("Needs", "Api")]
public sealed class ScreenTests(ApiServer server) : IClassFixture<ApiServer>
{
    private readonly TestVault _vault = new();

    [Fact]
    public async Task Signs_in_files_from_the_popup_and_shows_each_screen()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(ScreenApp));
        await session.Dispatch(async () =>
        {
            var engine = new VaultEngine(_vault.Paths, _vault.Probe, new ApiClient(new HttpClient(), new MemoryTokenStore()),
                null, _vault.Opener, _ => [], TestVault.Fast, TimeProvider.System);
            var main = new MainViewModel(engine);
            var window = new MainWindow { DataContext = main };
            FilingWindow? popup = null;
            ChangelogWindow? changelog = null;
            main.ChangelogRequested += ask => (changelog = new ChangelogWindow(ask)).Show();
            main.AskRequested += ask => (popup = new FilingWindow(ask)).Show();
            window.Show();
            engine.Start();
            await main.ConnectAsync();
            Save(window, "1-sign-in");

            main.SignIn!.Server = "http://not-local";
            await main.SignIn.SignInCommand.ExecuteAsync(null);
            Assert.Contains("https://", main.SignIn.Error);
            main.SignIn.Server = server.Url();
            main.SignIn.Email = "admin@test.local";
            main.SignIn.Password = "password12";
            await main.SignIn.SignInCommand.ExecuteAsync(null);
            await TestVault.Until(() => main.IsReady && main.Departments!.All.Count > 0, "sign-in");

            _vault.Download("Book1.xlsx", "100");
            _vault.Download("Bank letter.pdf", "pdf");
            await TestVault.Until(() => popup is not null, "the popup");
            var ask = (FilingViewModel)popup!.DataContext!;
            Assert.False(ask.FileCommand.CanExecute(null));

            // Real key presses, to prove that searching and choosing works.
            popup.KeyTextInput("tax");
            await Task.Delay(300);
            Save(popup, "2a-popup-search");
            Press(popup, Key.Tab);
            await TestVault.Until(() => ask.Department?.Code == "TAX", "the department");
            popup.KeyTextInput("rep");
            await Task.Delay(300);
            Press(popup, Key.Down);
            Press(popup, Key.Enter);
            await TestVault.Until(() => ask.Type?.Code == "Reply", "the type");
            ask.Subject = "PRA Notice";
            Save(popup, "2-popup");
            var first = popup;
            ask.FileCommand.Execute(null);
            await TestVault.Until(() => popup != first, "the next popup");
            popup.Close(); // Means Later.
            await TestVault.Until(() => main.Queue is [{ State: "Filed" }] && main.Unfiled.Count == 1, "one filed and one waiting");
            main.Tab = 1;
            await Task.Delay(300);
            Save(window, "3-filing");

            // Edited here, so the popup asks what changed.
            var filed = Directory.GetFiles(Path.Combine(_vault.Paths.Vault, "TAX", "Reply", "2026"))[0];
            _vault.Probe.Open(filed);
            await TestVault.Until(() => engine.Versions.Files is [{ State: WatchState.Open }], "open");
            File.WriteAllText(filed, "150");
            _vault.Probe.Close(filed);
            await TestVault.Until(() => changelog is not null, "the changelog popup");
            Assert.NotNull(changelog);
            changelog!.KeyTextInput("Corrected input tax for November");
            Save(changelog, "3a-changelog");
            ((ChangelogViewModel)changelog.DataContext!).SaveCommand.Execute(null);

            var files = main.Files!;
            files.Search = "input tax";
            await TestVault.Until(() => files.Files.Count == 1, "the search");
            files.Selected = files.Files[0];
            await TestVault.Until(() => files.Versions.Count == 2 && files.Versions[0].Changelog.StartsWith("Corrected"), "the history");
            files.SelectedVersion = files.Versions[1];
            files.AskRestoreCommand.Execute(null);
            window.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 2;
            await Task.Delay(300);
            Save(window, "3b-restore");
            await files.RestoreCommand.ExecuteAsync(null);
            Assert.Null(files.Error);
            Assert.Equal("100", File.ReadAllText(filed));
            await files.EditFromCommand.ExecuteAsync(null);
            await TestVault.Until(() => files.Drafts.Count == 1, "the draft");
            Save(window, "3c-draft");
            await files.ToggleFavouriteCommand.ExecuteAsync(files.Files[0]);
            Assert.Single(files.Favourites);
            Assert.Single(files.Recent);
            files.DepartmentFilter = files.DepartmentChoices.Single(d => d.Name == "Tax");
            Assert.Contains(files.TypeChoices, t => t.Name == "Reply");
            files.FromDate = DateTime.Today.AddDays(1);
            await TestVault.Until(() => files.Files.Count == 0, "the date filter");
            files.ClearFiltersCommand.Execute(null);
            await TestVault.Until(() => files.Files.Count == 1, "all files again");
            files.OpenFileCommand.Execute(files.Files[0].File.RelativePath);
            Assert.Equal(filed, _vault.Opener.Opened[^1]);

            var reminder = new ReminderWindow(new ReminderViewModel(main));
            reminder.Show();
            Save(reminder, "3d-reminder");
            ((ReminderViewModel)reminder.DataContext!).ShowCommand.Execute(null);
            Assert.Equal(1, main.Tab);
            main.DismissCommand.Execute(main.Unfiled[0].Path);
            await TestVault.Until(() => main.Unfiled.Count == 0, "the dismissed file to go");
            await files.DiscardDraftCommand.ExecuteAsync(files.Drafts[0].Key);

            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            foreach (var (index, name) in new[] { (0, "0-home"), (3, "4-activity"), (4, "5-departments"), (5, "6-settings") })
            {
                tabs.SelectedIndex = index;
                await Task.Delay(300);
                Save(window, name);
            }

            await main.Departments!.AddDepartmentCommand.ExecuteAsync(null);
            Assert.NotNull(main.Departments.Error);
            main.Departments.NewCode = "HR";
            main.Departments.NewName = "People";
            await main.Departments.AddDepartmentCommand.ExecuteAsync(null);
            Assert.Equal(2, main.Departments.Departments.Count);

            Assert.True(main.CanClose());
            await main.SignOutCommand.ExecuteAsync(null);
            await TestVault.Until(() => main.ShowSignIn, "sign-out");
            window.Close();
            await engine.DisposeAsync();
            return true;
        }, CancellationToken.None);
    }

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
    }

    private void Save(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var picture = window.CaptureRenderedFrame();
        var folder = Path.Combine(_vault.Paths.Root, "Screens");
        Directory.CreateDirectory(folder);
        using var file = File.Create(Path.Combine(folder, name + ".png"));
#pragma warning disable CS0618 // The simple overload is fine for test pictures.
        picture!.Save(file);
#pragma warning restore CS0618
    }
}
