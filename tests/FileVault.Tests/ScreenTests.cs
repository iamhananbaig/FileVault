using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileVault.Core;
using Page = FileVault.ViewModels.Page;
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
            var updates = new FakeUpdates();
            var main = new MainViewModel(engine, null, updates) { RefreshEvery = TimeSpan.FromSeconds(3) };
            var window = new MainWindow { DataContext = main };
            FilingWindow? popup = null;
            ChangelogWindow? changelog = null;
            main.ChangelogRequested += ask => (changelog = new ChangelogWindow(ask)).Show();
            main.AskRequested += ask => (popup = new FilingWindow(ask)).Show();
            window.Show();
            engine.Start();
            var signInAsked = 0;
            main.SignInNeeded += () => signInAsked++;
            await main.ConnectAsync();
            Assert.Equal(1, signInAsked); // Also when it started hidden in the tray.
            Save(window, "1-sign-in");
            var setup = new MainWindow { DataContext = new MainViewModel(new FoldersViewModel(Path.Combine(_vault.Paths.Root, "New PC"))) };
            setup.Show();
            Save(setup, "0-setup");
            setup.Close();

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
            Assert.False(ask.FileCommand.CanExecute(null));
            ask.IsNoCase = true;
            ask.Subject = "PRA Notice";
            Assert.True(ask.FileCommand.CanExecute(null));
            Save(popup, "2-popup");
            var first = popup;
            ask.FileCommand.Execute(null);
            await TestVault.Until(() => popup != first, "the next popup");
            popup.Close(); // Means Later.
            await TestVault.Until(() => main.Queue is [{ State: "Filed" }] && main.Unfiled.Count == 1, "one filed and one waiting");
            main.GoCommand.Execute(Page.Filing);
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
            await files.LoadAsync(); // As happens every minute: it must not change the choice or drop the question.
            Assert.Equal(1, files.SelectedVersion!.Version.VersionNo);
            Assert.NotNull(files.RestoreQuestion);
            var refresh = files.LoadAsync();
            files.SelectedVersion = files.Versions[0]; // Chosen while the server is still answering.
            files.SelectedVersion = files.Versions[1];
            files.AskRestoreCommand.Execute(null);
            await refresh;
            Assert.Equal(1, files.SelectedVersion!.Version.VersionNo);
            Assert.NotNull(files.RestoreQuestion);
            main.GoCommand.Execute(Page.Files);
            await Task.Delay(300);
            Save(window, "3b-restore");
            await files.RestoreCommand.ExecuteAsync(null);
            Assert.Null(files.Error);
            Assert.Equal("100", File.ReadAllText(filed));
            await TestVault.Until(() => files.HasVersion, "the restored version");
            await files.EditFromCommand.ExecuteAsync(null);
            await TestVault.Until(() => files.Drafts.Count == 1, "the draft");
            Save(window, "3c-draft");
            await files.ToggleFavouriteCommand.ExecuteAsync(files.Files[0]);
            await TestVault.Until(() => files.Favourites.Count == 1 && files.Recent.Count == 1, "the favourite");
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
            Assert.Equal(Page.Filing, main.Page);
            main.DismissCommand.Execute(main.Unfiled[0].Path);
            await TestVault.Until(() => main.Unfiled.Count == 0, "the dismissed file to go");
            await files.DiscardDraftCommand.ExecuteAsync(files.Drafts[0].Key);

            await WorkThroughACaseAsync();
            var folders = main.Settings!.Folders;
            var restarts = 0;
            main.RestartRequested += () => restarts++;
            folders.Vault = Path.Combine(_vault.Paths.Root, "Nowhere");
            folders.SaveCommand.Execute(null);
            Assert.Contains("Cannot find", folders.Error);
            Directory.CreateDirectory(folders.Vault);
            folders.SaveCommand.Execute(null);
            Assert.Contains("filed documents are not in", folders.Question);
            main.GoCommand.Execute(Page.Settings);
            await Task.Delay(300);
            Save(window, "8-folders-question");
            folders.UndoCommand.Execute(null);
            Assert.Equal(_vault.Paths.Vault, folders.Vault);
            folders.AddWatched(Path.Combine(_vault.Paths.Root, "Nowhere"));
            folders.SaveCommand.Execute(null);
            Assert.Null(folders.Error);
            Assert.Equal(1, restarts);
            Assert.Equal(3, FolderSettings.Load(_vault.Paths.Root)!.WatchFolders.Count);
            await ManagePeopleAsync();
            files.Selected = files.Files.Single(f => f.Name.Contains("PRA-Notice"));
            await TestVault.Until(() => files.Versions.Count > 0, "its versions");
            await files.ToggleFinalCommand.ExecuteAsync(null);
            Assert.True(files.Selected!.IsFinal);
            await files.StartDueCommand.ExecuteAsync(null);
            (files.DueTitle, files.DueOn) = ("Annual return", DateTime.Today.AddDays(40));
            await files.SaveDueCommand.ExecuteAsync(null);
            Assert.Null(files.Error);

            // Every page, light and dark.
            foreach (var theme in new[] { 1, 2 })
            {
                main.ThemeIndex = theme;
                Application.Current!.RequestedThemeVariant = theme == 2 ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
                foreach (var page in Enum.GetValues<Page>())
                {
                    main.GoCommand.Execute(page);
                    await Task.Delay(400);
                    Save(window, $"{(theme == 2 ? "dark" : "light")}-{page}");
                }
            }
            main.GoCommand.Execute(Page.People);
            window.GetVisualDescendants().OfType<TabControl>().First(t => t.IsEffectivelyVisible).SelectedIndex = 1;
            await Task.Delay(400);
            Save(window, "dark-Roles");
            Assert.Equal("Dark", engine.Settings.Theme);

            await main.Departments!.AddDepartmentCommand.ExecuteAsync(null);
            Assert.NotNull(main.Departments.Error);
            main.Departments.NewCode = "HR";
            main.Departments.NewName = "People";
            await main.Departments.AddDepartmentCommand.ExecuteAsync(null);
            Assert.Equal(2, main.Departments.Departments.Count);

            await LookAtCalendarAndHistoryAsync();
            await OfferUpdateAsync();
            await BackUpAndRestoreAsync();

            // The session ends by itself: here because the password was changed on another PC.
            var otherPc = new ApiClient(new HttpClient(), new MemoryTokenStore());
            await otherPc.LoginAsync(server.Url(), "admin@test.local", "password12", Guid.NewGuid(), default);
            await otherPc.ChangePasswordAsync("password12", "password34", "password34", default);
            await TestVault.Until(() => main.ShowSignIn && signInAsked == 3, "the question to sign in again");
            Assert.Contains("has ended", main.SignIn.Error);
            main.SignIn.Password = "password34";
            await main.SignIn.SignInCommand.ExecuteAsync(null);
            await TestVault.Until(() => main.IsReady, "the second sign-in");

            Assert.True(main.CanClose());
            await main.SignOutCommand.ExecuteAsync(null);
            await TestVault.Until(() => main.ShowSignIn, "sign-out");
            Assert.Equal(3, signInAsked); // Signing out on purpose asks nothing.
            window.Close();
            await engine.DisposeAsync();
            return true;

            // File a notice, a reply and a proof through the popup, add an annex, submit, and make the folder.
            async Task WorkThroughACaseAsync()
            {
                var cases = main.Cases!;
                NoticesWindow? notices = null;
                main.NoticesRequested += ask => (notices = new NoticesWindow(ask)).Show();
                main.GoCommand.Execute(Page.Cases);
                var notice = await AskAsync("PRA letter.pdf", "Notice");
                Assert.True(notice.AsksForCase);
                notice.Subject = "Letter";
                Assert.False(notice.FileCommand.CanExecute(null)); // New or existing case must be answered.
                notice.IsNewCase = true;
                (notice.CaseTitle, notice.CaseCode, notice.Authority, notice.TaxPeriod) = ("Sales tax, November 2026", "PRA Nov26", "PRA", "Nov 2026");
                Assert.False(notice.FileCommand.CanExecute(null)); // The due date is never worked out.
                (notice.NoticeNo, notice.DueOn, notice.Subject) = ("PRA/4411", DateTime.Today.AddDays(6), "");
                Save(popup!, "7-popup-notice");
                notice.FileCommand.Execute(null);
                await FiledAsync("PRA letter.pdf");
                await cases.LoadAsync();
                cases.Selected = Assert.Single(cases.Cases);
                await TestVault.Until(() => cases.HasDetails && cases.Rounds.Count == 1, "the case");
                Assert.Equal("Reply due", cases.Details!.Info.Status);

                foreach (var (name, type) in new[] { ("Answer.docx", "Reply"), ("Bills.xlsx", "Working") })
                {
                    var next = await AskAsync(name, type);
                    await TestVault.Until(() => next.Case is not null, "the case on the screen to be suggested");
                    Assert.Equal("Round 1", next.Round!.Name);
                    if (type == "Reply") Save(popup!, "7a-popup-reply");
                    next.FileCommand.Execute(null);
                    await FiledAsync(name);
                }
                await cases.LoadAsync();
                var round = cases.Rounds[0];
                Assert.Equal(["Notice", "Reply", "Working"], round.Files.Select(f => f.Label));
                cases.AddAnnexesCommand.Execute(round.Files[1]);
                await TestVault.Until(() => cases.Picks.Count > 2, "the vault files");
                foreach (var pick in cases.Picks.Where(p => p.Name.Contains("Working") || p.Name.Contains("PRA-Notice"))) pick.IsPicked = true;
                Save(window, "7b-annexes");
                await cases.SaveFilesCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                var annexes = cases.Rounds[0].Files[1].Annexes;
                Assert.Equal(["A", "B"], annexes.Select(a => a.Info.Letter));
                await cases.AnnexDownCommand.ExecuteAsync(annexes[0]);
                Assert.Equal(annexes[0].Info.Id, cases.Rounds[0].Files[1].Annexes[1].Info.Id);

                // A batch of new files: one from Downloads, one from any other folder, and one dropped from Outlook.
                var elsewhere = Path.Combine(_vault.Paths.Root, "Bank statement.pdf");
                File.WriteAllText(elsewhere, "bank");
                cases.AddAnnexesCommand.Execute(cases.Rounds[0].Files[1]);
                cases.AddNewAnnexes([elsewhere, elsewhere, "notes.txt"]);
                Assert.Contains("notes.txt", cases.Error);
                var popups = popup;
                await main.AcceptDropAsync([new DroppedFile("Sales_ledger.xlsx", null, s => s.WriteByte(1)), new DroppedFile("Purchases.xlsx", null, s => s.WriteByte(2))]);
                Assert.Equal(["Bank statement", "Sales ledger", "Purchases"], cases.NewAnnexes.Select(a => a.Title));
                Assert.Equal("TAX: Working", cases.AnnexType!.Text);
                cases.NewAnnexes[2].Title = " ";
                await cases.SaveFilesCommand.ExecuteAsync(null);
                Assert.Contains("Enter a title for Purchases", cases.Error);
                cases.NewAnnexes[2].Title = "Purchase register";
                await Task.Delay(300);
                Save(window, "7e-annex-batch");
                await cases.SaveFilesCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                cases.StartSubmitCommand.Execute(cases.Rounds[0]);
                await cases.SaveSubmitCommand.ExecuteAsync(null);
                Assert.NotNull(cases.Error); // Still being filed, or no proof: never submitted without them.
                cases.CancelCommand.Execute(null);
                await TestVault.Until(() => cases.AnnexStatus is null && cases.Rounds[0].Files[1].Annexes.Count == 5, "the batch to be filed");
                Assert.Equal(["Bank statement", "Sales ledger", "Purchase register"], cases.Rounds[0].Files[1].Annexes.Skip(2).Select(a => a.Info.Title));
                Assert.Same(popups, popup); // No popup for any of them.
                Assert.True(File.Exists(elsewhere));
                Assert.False(File.Exists(Path.Combine(_vault.Paths.Downloads, "Sales_ledger.xlsx")));
                foreach (var extra in cases.Rounds[0].Files[1].Annexes.Skip(2).ToList()) await cases.RemoveAnnexCommand.ExecuteAsync(extra);

                await TestVault.Until(() => cases.DueDates.Count == 1, "the due date");
                await TestVault.Until(() => notices is not null, "the reminder 7 days before", 70);
                Save(notices!, "7c-reminder");
                notices!.Close();

                cases.ExtendCommand.Execute(cases.CaseDueDates[0]);
                (cases.Date, cases.Reason) = (DateTime.Today.AddDays(12), "Extension granted");
                await cases.SaveExtendCommand.ExecuteAsync(null);
                Assert.Contains("Extension granted", cases.CaseDueDates[0].Extended);

                cases.StartSubmitCommand.Execute(cases.Rounds[0]);
                Assert.True(cases.LacksProof);
                await cases.SaveSubmitCommand.ExecuteAsync(null);
                Assert.Contains("no proof", cases.Error);
                Assert.True(cases.HasForm);
                cases.SubmitWithoutProof = true;
                Save(window, "7d-submit");
                await cases.SaveSubmitCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                Assert.Equal("Waiting for authority", cases.Details!.Info.Status);
                Assert.False(cases.Rounds[0].CanAdd);

                await cases.MakeFolderCommand.ExecuteAsync(cases.Rounds[0]);
                Assert.Null(cases.Error);
                var folder = Path.Combine(_vault.Paths.Submissions, "PRA-Nov26-R1");
                Assert.Equal(["00_Reply.docx", "01_Annex-A.xlsx", "02_Annex-B.xlsx"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());
                Assert.StartsWith(folder, _vault.Opener.Folders[^1]);

                await HearingsAndAppealsAsync(cases);

                // A further reply starts as a copy and is asked about like any other file.
                var before = popup;
                await cases.CopyReplyCommand.ExecuteAsync(cases.Rounds[^1].Files[1]);
                await TestVault.Until(() => popup != before, "the popup for the copy");
                Assert.Contains("further reply", ((FilingViewModel)popup!.DataContext!).FileName);
                popup.Close();
            }

            async Task HearingsAndAppealsAsync(CasesViewModel cases)
            {
                var original = cases.Details!.Info.Id;
                HearingRow Latest() => cases.Timeline.OfType<HearingRow>().First();

                cases.AddHearingCommand.Execute(null);
                (cases.Date, cases.Place, cases.Officer, cases.Attendees) = (DateTime.Today.AddDays(9), "PRA office", "Mr Khan", "Sana");
                await cases.SaveHearingCommand.ExecuteAsync(null);
                Assert.Equal("Choose a time.", cases.Error);
                cases.Time = new TimeSpan(10, 30, 0);
                Save(window, "9a-hearing");
                await cases.SaveHearingCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                Assert.Equal(DateTime.Today.AddDays(9).AddHours(10.5), Latest().Info.StartsAt);
                Assert.Equal("Hearing fixed", cases.Details!.Info.Status);
                Assert.False(cases.CaseDueDates.Single(d => d.Info.Kind == "hearing").CanChange);

                // Papers for the hearing: a new file, with an annex from the vault.
                cases.AddPapersCommand.Execute(Latest());
                Assert.Equal("hearing paper", cases.Label!.Key);
                cases.AddNewAnnexes([_vault.Download("Arguments.docx", "arguments")]);
                cases.AnnexType = cases.AnnexTypes.Single(t => t.Name == "Working");
                await cases.SaveFilesCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                await TestVault.Until(() => cases.AnnexStatus is null && Latest().Files.Count == 1, "the hearing paper");
                cases.AddAnnexesCommand.Execute(Latest().Files[0]);
                await TestVault.Until(() => cases.Picks.Count > 2, "the vault files again");
                cases.Picks.First(p => p.Name.Contains("PRA-Notice")).IsPicked = true;
                await cases.SaveFilesCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                Assert.Equal("A", Assert.Single(Latest().Files[0].Annexes).Info.Letter);
                cases.StartSubmitPapersCommand.Execute(Latest());
                await cases.SavePapersCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                await TestVault.Until(() => Latest().Files[0].SentText == "Version 1 was submitted", "the submitted version");
                Assert.False(Latest().CanAdd);

                cases.RecordResultCommand.Execute(Latest());
                await cases.SaveResultCommand.ExecuteAsync(null);
                Assert.Equal("Choose what happened.", cases.Error);
                cases.Result = cases.Results[0];
                (cases.Date, cases.Notes) = (DateTime.Today.AddDays(30), "Officer on leave");
                Save(window, "9b-result");
                await cases.SaveResultCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                Assert.Equal(["Hearing 2", "Hearing 1"], cases.Timeline.OfType<HearingRow>().Select(h => h.Title));
                Assert.StartsWith("Adjourned to", cases.Timeline.OfType<HearingRow>().Last().Status);

                // An order with its own new file.
                cases.AddOrderCommand.Execute(null);
                (cases.OrderNo, cases.OrderDate, cases.Amount, cases.OrderResult) = ("O-15", DateTime.Today, "lots", cases.OrderResults[2]);
                cases.AddNewAnnexes([_vault.Download("Order 15.pdf", "order")]);
                await cases.SaveOrderCommand.ExecuteAsync(null);
                Assert.Equal("Choose a type for the new files.", cases.Error);
                cases.AnnexType = cases.AnnexTypes.Single(t => t.Name == "Notice");
                await cases.SaveOrderCommand.ExecuteAsync(null);
                Assert.Equal("Enter the amount as a number.", cases.Error);
                cases.Amount = 125000.ToString("N0");
                Assert.False(cases.AsksRoundDue);
                Save(window, "9c-order");
                await cases.SaveOrderCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                OrderRow Order() => cases.Timeline.OfType<OrderRow>().Single();
                await TestVault.Until(() => cases.AnnexStatus is null && Order().HasFile, "the order's file");
                Assert.True(Order().Info.NeedsNextStep);
                Assert.Equal(125000m, Order().Info.Amount);
                Save(window, "9d-timeline");

                // Typed wrongly: the order, and a hearing that never was.
                cases.EditOrderCommand.Execute(Order());
                Assert.Equal(("O-15", "125000", false), (cases.OrderNo, cases.Amount, cases.TakesFiles));
                (cases.OrderNo, cases.Amount) = ("O-16", "");
                Save(window, "9g-change-order");
                await cases.SaveOrderCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                Assert.Equal(("O-16", null), (Order().Info.OrderNo, Order().Info.Amount));
                cases.EditHearingCommand.Execute(Latest());
                cases.Time = new TimeSpan(14, 0, 0);
                Save(window, "9h-change-hearing");
                await cases.SaveHearingDetailsCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                Assert.Equal(14, Latest().Info.StartsAt.Hour);
                cases.AskRemoveHearingCommand.Execute(Latest());
                Save(window, "9i-remove");
                await cases.ConfirmRemoveCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                Assert.Equal((1, "Fixed"), (Latest().Info.HearingNo, Latest().Status));

                // The round was submitted, and its proof can still be added.
                Assert.True(cases.Rounds[0].CanAddProof);
                cases.AddProofCommand.Execute(cases.Rounds[0]);
                Assert.False(cases.ChoosesLabel);
                cases.AddNewAnnexes([_vault.Download("Courier receipt.pdf", "late proof")]);
                cases.AnnexType = cases.AnnexTypes.Single(t => t.Name == "Proof");
                await cases.SaveFilesCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                await TestVault.Until(() => cases.AnnexStatus is null && cases.Rounds[0].Files.Any(f => f.Name.Contains("Courier")), "the late proof");

                // Closed, and then news: the case opens again and says so.
                await cases.ToggleClosedCommand.ExecuteAsync(null);
                Assert.True(cases.IsClosed);
                cases.RecordResultCommand.Execute(Latest());
                cases.Result = cases.Results[2];
                await cases.SaveResultCommand.ExecuteAsync(null);
                Assert.Equal("Result recorded. This opened the case again.", cases.Done);

                await cases.GiveCaseCommand.ExecuteAsync(null);
                Assert.NotEmpty(cases.People);
                Save(window, "9j-hand-over");
                await cases.SaveGiveCommand.ExecuteAsync(null);
                Assert.EndsWith("takes over.", cases.Done);

                cases.ChooseStepCommand.Execute(Order());
                cases.Step = cases.Steps[1];
                await cases.SaveStepCommand.ExecuteAsync(null);
                Assert.Equal("Choose a date.", cases.Error);
                cases.Date = DateTime.Today.AddDays(28);
                await cases.SaveStepCommand.ExecuteAsync(null);
                Assert.False(Order().Info.NeedsNextStep);

                cases.StartAppealCommand.Execute(Order());
                (cases.Forum, cases.Date) = ("Commissioner Appeals", DateTime.Today.AddDays(28));
                cases.Picks[0].IsPicked = true;
                Save(window, "9e-appeal");
                await cases.SaveAppealCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                await TestVault.Until(() => cases.Details?.Info.ParentCaseId == original && cases.Chain.Count == 2, "the appeal");
                Assert.Equal(("PRA-Nov26-A", "Appeal due"), (cases.Details!.Info.ShortCode, cases.Details.Info.Status));
                Assert.Equal(2, cases.OtherFiles.Count);

                // Sent back: the original gets a new round.
                cases.AddOrderCommand.Execute(null);
                (cases.OrderNo, cases.OrderDate, cases.OrderResult, cases.OrderFile) = ("A-2", DateTime.Today, cases.OrderResults[3], null);
                Assert.True(cases.AsksRoundDue);
                await cases.SaveOrderCommand.ExecuteAsync(null);
                Assert.Contains("reply due date", cases.Error);
                cases.RoundDue = DateTime.Today.AddDays(14);
                await cases.SaveOrderCommand.ExecuteAsync(null);
                Assert.Null(cases.Error);
                Save(window, "9f-chain");
                await cases.ShowChainCommand.ExecuteAsync(cases.Chain[0]);
                await TestVault.Until(() => cases.Details?.Info.Id == original, "the original case");
                Assert.Equal("Round 2: sent back by the appeal order", cases.Rounds[0].Title);
                Assert.Equal("Reply due", cases.Details!.Info.Status);
                cases.CancelCommand.Execute(null);
            }

            async Task<FilingViewModel> AskAsync(string name, string type)
            {
                var before = popup;
                _vault.Download(name, name);
                await TestVault.Until(() => popup != before && popup!.DataContext is FilingViewModel f && f.FileName == name, $"the popup for {name}");
                var ask = (FilingViewModel)popup!.DataContext!;
                ask.Department = ask.Departments.Single(d => d.Code == "TAX");
                ask.Type = ask.Types.Single(t => t.Code == type);
                return ask;
            }

            Task FiledAsync(string name) => TestVault.Until(() => main.Queue.Any(q => q.Name == name && q.IsFiled), $"{name} to be filed");

            async Task LookAtCalendarAndHistoryAsync()
            {
                var calendar = main.Calendar!;
                var person = engine.Api.User!.Id;
                var today = DateOnly.FromDateTime(DateTime.Today);
                var file = (await engine.Api.FilesAsync(new FileQuery(), default))[0].Id;
                foreach (var title in new[] { "Pay penalty", "Send annual return", "Collect certificate", "Call the consultant" })
                    await engine.Api.AddDueDateAsync(null, file, title, today, person, default);
                await engine.Api.AddDueDateAsync(null, file, "Late payment", today.AddDays(-1), person, default);
                main.GoCommand.Execute(Page.Calendar);
                await TestVault.Until(() => calendar.Selected!.Entries.Count >= 4, "today's dates");
                Assert.Equal((today, 42, DayOfWeek.Monday), (calendar.Selected!.Date, calendar.Days.Count, calendar.Days[0].Date.DayOfWeek));
                Assert.Equal(2, calendar.Selected.Shown.Count);
                Assert.NotNull(calendar.Selected.More);
                Assert.Equal(["Everyone", "Test Admin"], calendar.People.Select(p => p.Name));
                await Task.Delay(300);
                Save(window, "8d-calendar");

                var before = calendar.Selected.Entries.Count(e => e.IsDone);
                await main.Cases!.FinishDueCommand.ExecuteAsync(calendar.Selected.Entries.First(e => e.Title == "Pay penalty").Row);
                await TestVault.Until(() => calendar.Selected!.Entries.Count(e => e.IsDone) == before + 1, "the calendar to follow");
                await calendar.NextCommand.ExecuteAsync(null);
                Assert.Equal((1, today.AddMonths(1).Month), (calendar.Selected!.Date.Day, calendar.Month.Month));
                await calendar.TodayCommand.ExecuteAsync(null);
                Assert.Equal(today, calendar.Selected!.Date);

                var history = main.History!;
                Assert.True(main.CanSeeHistory);
                main.GoCommand.Execute(Page.History);
                await TestVault.Until(() => history.Rows.Count > 0 && !history.IsLoading, "the history");
                Assert.Contains(history.Rows, r => r.HasChanges);
                Assert.All(history.Rows, r => Assert.InRange(r.Info.At, DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(1)));
                await Task.Delay(300);
                Save(window, "8e-history");
                var loaded = history.Rows.Count;
                if (history.HasMore)
                {
                    await history.MoreCommand.ExecuteAsync(null);
                    Assert.True(history.Rows.Count > loaded);
                    Assert.Equal(history.Rows.Count, history.Rows.Select(r => r.Info.Id).Distinct().Count());
                }
                history.Search = "no such thing";
                await TestVault.Until(() => history.IsEmpty, "the search");
                await history.ClearCommand.ExecuteAsync(null);
                Assert.NotEmpty(history.Rows);
            }

            async Task OfferUpdateAsync()
            {
                var wanted = 0;
                main.UpdateRequested += () => wanted++;
                await main.Updates!.CheckCommand.ExecuteAsync(null);
                Assert.False(main.Updates.IsReady);
                updates.Fails = true;
                await main.Updates.CheckCommand.ExecuteAsync(null);
                Assert.NotNull(main.Updates.Error);
                (updates.Fails, updates.Newer) = (false, "9.9.9");
                await main.Updates.CheckCommand.ExecuteAsync(null);
                Assert.True(main.HasMessage);
                main.GoCommand.Execute(Page.Settings);
                await Task.Delay(300);
                Save(window, "8f-update");
                main.Updates.InstallCommand.Execute(null);
                Assert.Equal(1, wanted);
                updates.Newer = null;
                await main.Updates.CheckCommand.ExecuteAsync(null);
            }

            // Back up by hand, change something, and go back to the backup.
            async Task BackUpAndRestoreAsync()
            {
                var settings = main.Settings!;
                main.GoCommand.Execute(Page.Settings);
                Assert.True(settings.CanRestore);
                await settings.BackUpNowCommand.ExecuteAsync(null);
                Assert.Null(settings.BackupError);
                Assert.Contains("_manual_vault-db", settings.BackupDone);
                var backup = Assert.Single(settings.Backups);
                await engine.Api.AddDepartmentAsync("LATER", "Added after the backup", default);
                var filed = Directory.GetFiles(_vault.Paths.Vault, "*", SearchOption.AllDirectories).Where(f => !f.Contains("_Backup")).Order().ToList();

                settings.AskRestoreCommand.Execute(backup);
                (settings.SecretKey, settings.Password) = (ApiServer.Keys.Secret, "password12");
                await settings.RestoreCommand.ExecuteAsync(null);
                Assert.Equal("Tick the box to confirm.", settings.BackupError);
                (settings.Understood, settings.Password) = (true, "not mine");
                await settings.RestoreCommand.ExecuteAsync(null);
                Assert.Contains("password is not correct", settings.BackupError);
                Assert.True(main.IsReady);
                Assert.Single(settings.Backups); // A typing mistake stores nothing.
                settings.Password = "password12";
                window.Height = 1500;
                Save(window, "8b-restore");
                window.Height = 780;
                await settings.RestoreCommand.ExecuteAsync(null);
                Assert.Null(settings.BackupError);
                Assert.Equal(("", ""), (settings.SecretKey, settings.Password));
                await TestVault.Until(() => main.ShowSignIn && signInAsked == 2, "the sign-in after restoring");
                Assert.Contains("was restored", main.SignIn!.Error);
                Save(window, "8c-restored");

                main.SignIn.Password = "password12";
                await main.SignIn.SignInCommand.ExecuteAsync(null);
                await TestVault.Until(() => main.IsReady, "the sign-in");
                Assert.DoesNotContain(await engine.Api.DepartmentsAsync(default), d => d.Code == "LATER");
                await settings.LoadBackupsAsync();
                Assert.Equal(2, settings.Backups.Count); // Also how it was just before, so there is a way back.
                Assert.Equal(filed, Directory.GetFiles(_vault.Paths.Vault, "*", SearchOption.AllDirectories).Where(f => !f.Contains("_Backup")).Order());
            }

            async Task ManagePeopleAsync()
            {
                var people = main.People!;
                await people.LoadAsync();
                people.RoleName = "Reader";
                await people.SaveRoleCommand.ExecuteAsync(null);
                Assert.Null(people.Error);
                (people.Name, people.Email, people.Password) = ("Sana", "sana@test.local", "temporary1");
                await people.SaveUserCommand.ExecuteAsync(null);
                Assert.Equal("Choose a role.", people.Error);
                people.Role = people.Roles.Single(r => r.Info.Name == "Reader");
                await people.SaveUserCommand.ExecuteAsync(null);
                Assert.Null(people.Error);
                people.SelectedUser = people.Users.Single(u => u.Info.Name == "Sana");
                Assert.False(people.IsNewUser);
                // Switching off someone who still has a case asks who takes it over.
                var sana = people.SelectedUser.Info.Id;
                var given = await engine.Api.AddCaseAsync(new NewCase("Old matter", "OLD-1", null, null, null, null), default);
                await engine.Api.GiveCaseAsync(given, sana, default);
                main.GoCommand.Execute(Page.People);
                await TestVault.Until(() => !people.IsBusy && people.SelectedUser?.Info.Id == sana, "the page");
                people.IsActive = false;
                Assert.True(people.AsksHandOver);
                await people.SaveUserCommand.ExecuteAsync(null);
                Assert.Contains("1 case", people.Error);
                people.HandOverTo = people.Others.Single(u => u.Info.Name == "Test Admin");
                Save(window, "7a-hand-over");
                await people.SaveUserCommand.ExecuteAsync(null);
                Assert.Null(people.Error);
                Assert.Equal("Test Admin", (await engine.Api.CaseAsync(given, default)).OwnerName);
                Assert.False(people.Users.Single(u => u.Info.Id == sana).Info.IsActive);
                await engine.Api.CloseCaseAsync(given, true, default);
                people.SelectedRole = people.Roles.Single(r => r.Info.Name == "Staff");
                Assert.Equal(5, people.RolePermissions.Count(p => p.IsOn));
                people.SelectedRole = people.Roles.Single(r => r.Info.IsAdmin);
                Assert.False(people.CanChangeRole);
                people.SelectedRole = people.Roles.Single(r => r.Info.Name == "Staff");
            }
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

internal sealed class FakeUpdates : IUpdates
{
    public string? Newer { get; set; }
    public bool Fails { get; set; }
    public bool IsInstalled => true;
    public Task<string?> DownloadAsync(CancellationToken cancel) => Fails ? throw new HttpRequestException("No connection") : Task.FromResult(Newer);
}
