using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bonsai.Configuration;
using Bonsai.Design;
using Bonsai.NuGet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NuGet.Configuration;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;

namespace Bonsai.Tests;

[TestClass]
public sealed class PackageInstallServiceTests
{
    static readonly NuGetFramework ProjectFramework = NuGetFramework.Parse("net472");
    static readonly PackageIdentity Editor = new("Editor", NuGetVersion.Parse("1.0.0"));
    static readonly PackageIdentity Dependency = new("Example.Dependency", NuGetVersion.Parse("1.2.0"));
    static readonly PackageIdentity AudioV1 = new("Example.Audio", NuGetVersion.Parse("1.0.0"));
    static readonly PackageIdentity AudioV2 = new("Example.Audio", NuGetVersion.Parse("2.0.0"));
    static readonly PackageIdentity AudioV3Beta = new("Example.Audio", NuGetVersion.Parse("3.0.0-beta1"));
    static readonly PackageIdentity PreviewOnly = new("Example.Preview", NuGetVersion.Parse("0.1.0-alpha"));

    string rootPath;

    string FeedPath => Path.Combine(rootPath, "feed");

    string PackagesPath => Path.Combine(rootPath, "Packages");

    string ConfigurationPath => Path.Combine(rootPath, "Bonsai.config");

    ISettings settings;

    [TestInitialize]
    public void Initialize()
    {
        rootPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(FeedPath);
        Directory.CreateDirectory(PackagesPath);
        File.WriteAllText(
            Path.Combine(rootPath, "NuGet.config"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config>
                <add key="globalPackagesFolder" value="{Path.Combine(rootPath, "global")}" />
              </config>
              <packageSources>
                <clear />
                <add key="test feed" value="{FeedPath}" />
              </packageSources>
            </configuration>
            """);
        settings = Settings.LoadSpecificSettings(rootPath, "NuGet.config");
        AddPackage(Dependency);
        AddPackage(AudioV1);
        AddPackage(AudioV2, new PackageDependency(Dependency.Id, VersionRange.Parse("1.0.0")));
        AddPackage(AudioV3Beta);
        AddPackage(PreviewOnly);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(rootPath, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void AddPackage(PackageIdentity package, params PackageDependency[] dependencies)
    {
        AddPackage(FeedPath, package, dependencies);
    }

    static void AddPackage(string feedPath, PackageIdentity package, params PackageDependency[] dependencies)
    {
        var builder = new PackageBuilder
        {
            Id = package.Id,
            Version = package.Version,
            Description = package.Id
        };
        builder.Authors.Add(nameof(PackageInstallServiceTests));
        builder.Files.Add(new PhysicalPackageFile(new MemoryStream(new byte[] { 0 })) { TargetPath = "content/placeholder.txt" });
        if (dependencies.Length > 0)
        {
            builder.DependencyGroups.Add(new PackageDependencyGroup(NuGetFramework.AnyFramework, dependencies.ToList()));
        }

        using var stream = File.Create(Path.Combine(feedPath, $"{package.Id}.{package.Version}.nupkg"));
        builder.Save(stream);
    }

    LicenseAwarePackageManager CreatePackageManager()
    {
        return new LicenseAwarePackageManager(settings, new PackageSourceProvider(settings), PackagesPath);
    }

    PackageConfiguration CreateConfiguration(params PackageIdentity[] packages)
    {
        var references = string.Concat(packages.Select(package =>
            $"""<Package id="{package.Id}" version="{package.Version}" />"""));
        File.WriteAllText(
            ConfigurationPath,
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <PackageConfiguration>
              <Packages>{references}</Packages>
            </PackageConfiguration>
            """);
        return ConfigurationHelper.Load(ConfigurationPath);
    }

    PackageInstallService CreateService(PackageConfiguration configuration = null)
    {
        return new PackageInstallService(CreatePackageManager(), configuration ?? CreateConfiguration());
    }

    static PackageInstallInfo Info(string installedVersion = null, bool license = false)
    {
        return new PackageInstallInfo("Example.Audio", "2.0.0", "test feed", @"C:\feed", installedVersion, license);
    }

    // Two package sources with different versions of the same package: feed A has only 2.5.0
    // and feed B has only 2.0.0, listed in either order.
    LicenseAwarePackageManager CreateTwoFeedPackageManager(bool feedAFirst)
    {
        var feedA = Path.Combine(rootPath, "feedA");
        var feedB = Path.Combine(rootPath, "feedB");
        Directory.CreateDirectory(feedA);
        Directory.CreateDirectory(feedB);
        AddPackage(feedA, new PackageIdentity(AudioV1.Id, NuGetVersion.Parse("2.5.0")));
        AddPackage(feedB, new PackageIdentity(AudioV1.Id, NuGetVersion.Parse("2.0.0")));
        var sourceA = $"""<add key="feed A" value="{feedA}" />""";
        var sourceB = $"""<add key="feed B" value="{feedB}" />""";
        return CreatePackageManager("TwoFeeds.config", feedAFirst ? sourceA + sourceB : sourceB + sourceA);
    }

    // A package source whose folder does not exist, so any lookup that reaches it finds nothing.
    LicenseAwarePackageManager CreateMissingFeedPackageManager()
    {
        var missingFeed = Path.Combine(rootPath, "missing");
        return CreatePackageManager("MissingFeed.config", $"""<add key="missing feed" value="{missingFeed}" />""");
    }

    LicenseAwarePackageManager CreatePackageManager(string configFileName, string packageSources)
    {
        File.WriteAllText(
            Path.Combine(rootPath, configFileName),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config>
                <add key="globalPackagesFolder" value="{Path.Combine(rootPath, "global")}" />
              </config>
              <packageSources>
                <clear />
                {packageSources}
              </packageSources>
            </configuration>
            """);
        var feedSettings = Settings.LoadSpecificSettings(rootPath, configFileName);
        return new LicenseAwarePackageManager(feedSettings, new PackageSourceProvider(feedSettings), PackagesPath);
    }

    // A service whose dialog and close are replaced, so the request guard can be exercised.
    PackageInstallService CreateRequestService(Form owner, List<Form> closed)
    {
        var service = CreateService();
        service.Owner = owner;
        service.CanRestart = true;
        service.ConfirmInstall = (window, package) => throw new AssertFailedException("The user was asked.");
        service.ScheduleClose = closed.Add;
        return service;
    }

    static readonly string[] HostileRequests =
    [
        "Foo --bar@1.0.0",
        "Foo\" --debug \"@1.0.0",
        "a@b@1.0.0",
        @"..\..\x@1.0.0",
        "-x@1.0.0",
        "/x@1.0.0",
        "http://evil/x@1.0.0",
        "Foo\r\nBar@1.0.0",
        "Foo@1.0.0 --property:x=y",
        "Foo@1.0.0 --x",
        "Foo@not-a-version!",
        "Foo@1.0.0-" + new string('a', 100),
        new string('A', 5000) + "@1.0.0",
    ];

    static readonly string[] HostilePackageIds =
    [
        "Example.Audio --debug",
        "Example.Audio\"",
        @"..\feed\Example.Audio",
        "..",
        @"C:\Windows",
        "http://evil.example/x",
        "-Example.Audio",
        "/Example.Audio",
        "Example.Audio@2.0.0",
        "Exa*",
        "*",
        "Example.Audio\u0000",
        new string('A', 5000),
        "Example.Audio\r\nX",
    ];

    static readonly string[] HostileVersions =
    [
        "latest",
        "1.0.0 --x",
        "[1.0,3.0)",
        "*",
        "v2.0.0",
        "1.0.0\" --debug \"",
        "1.0.0-" + new string('a', 100),
    ];

    #region Finding a package

    [TestMethod]
    public async Task FindPackage_NoVersion_ChoosesTheHighestStableVersion()
    {
        var package = await CreateService().FindPackageAsync("example.audio", null, CancellationToken.None);
        Assert.IsNotNull(package);
        Assert.AreEqual(AudioV2.Id, package.Id, "the id is spelled as the package source spells it");
        Assert.AreEqual("2.0.0", package.Version);
        Assert.AreEqual("test feed", package.SourceName);
        Assert.AreEqual(FeedPath, package.Source);
        Assert.IsFalse(package.IsInstalled);
        Assert.IsFalse(package.RequiresLicenseAcceptance);
    }

    [TestMethod]
    public async Task FindPackage_OnlyPrereleaseVersions_ChoosesTheHighestPrerelease()
    {
        var package = await CreateService().FindPackageAsync(PreviewOnly.Id, null, CancellationToken.None);
        Assert.AreEqual("0.1.0-alpha", package.Version);
    }

    [TestMethod]
    public async Task FindPackage_RequestedVersion_ChoosesThatVersion()
    {
        var service = CreateService();
        Assert.AreEqual("1.0.0", (await service.FindPackageAsync(AudioV1.Id, "1.0", CancellationToken.None)).Version);
        Assert.AreEqual("3.0.0-beta1", (await service.FindPackageAsync(AudioV1.Id, "3.0.0-beta1", CancellationToken.None)).Version);
        Assert.IsNull(await service.FindPackageAsync(AudioV1.Id, "9.9.9", CancellationToken.None));
    }

    [TestMethod]
    public async Task FindPackage_UnknownPackage_ReturnsNull()
    {
        Assert.IsNull(await CreateService().FindPackageAsync("Example.Missing", null, CancellationToken.None));
    }

    [TestMethod]
    public async Task FindPackage_PackageInConfiguration_IsReportedAsInstalled()
    {
        var service = CreateService(CreateConfiguration(AudioV1));
        var package = await service.FindPackageAsync("EXAMPLE.AUDIO", "2.0.0", CancellationToken.None);
        Assert.IsTrue(package.IsInstalled);
        Assert.AreEqual("1.0.0", package.InstalledVersion);
        Assert.AreEqual(AudioV1.Id, package.Id);
    }

    [TestMethod]
    public async Task FindPackage_InvalidArguments_Throw()
    {
        var service = CreateService();
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => service.FindPackageAsync(" ", null, CancellationToken.None));
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => service.FindPackageAsync(AudioV1.Id, "not a version", CancellationToken.None));
    }

    [TestMethod]
    public void SelectVersion_ComparesVersionsAcrossSources()
    {
        var feeds = new[]
        {
            new PackageFeedVersions("first", "a", new[] { new PackageVersionInfo(AudioV1, false), new PackageVersionInfo(AudioV3Beta, false) }),
            new PackageFeedVersions("second", "b", new[] { new PackageVersionInfo(AudioV2, true), new PackageVersionInfo(AudioV1, false) })
        };

        var highest = PackageInstallService.SelectVersion(feeds, AudioV1.Id, requestedVersion: null);
        Assert.AreEqual("second", highest.SourceName);
        Assert.AreEqual(AudioV2.Version, highest.Package.Identity.Version);
        Assert.IsTrue(highest.Package.RequiresLicenseAcceptance);

        var requested = PackageInstallService.SelectVersion(feeds, AudioV1.Id, AudioV1.Version);
        Assert.AreEqual("first", requested.SourceName, "a requested version comes from the first source which has it");
        Assert.IsNull(PackageInstallService.SelectVersion(feeds, "Other", null));
    }

    [TestMethod]
    public async Task FindPackage_HostilePackageId_IsRefusedBeforeAnySourceIsQueried()
    {
        // a lookup which reaches the only package source finds nothing, rather than failing
        var service = new PackageInstallService(CreateMissingFeedPackageManager(), CreateConfiguration());
        Assert.IsNull(await service.FindPackageAsync(AudioV1.Id, null, CancellationToken.None));
        foreach (var packageId in HostilePackageIds)
        {
            var error = await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.FindPackageAsync(packageId, null, CancellationToken.None),
                packageId);
            StringAssert.Contains(error.Message, "not valid");
            Assert.IsFalse(error.Message.Contains(packageId), "the identifier is not repeated");
        }
    }

    [TestMethod]
    public async Task FindPackage_HostileVersion_IsRefusedBeforeAnySourceIsQueried()
    {
        var service = new PackageInstallService(CreateMissingFeedPackageManager(), CreateConfiguration());
        foreach (var version in HostileVersions)
        {
            var error = await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.FindPackageAsync(AudioV1.Id, version, CancellationToken.None),
                version);
            StringAssert.Contains(error.Message, "not a valid package version");
        }
    }

    [TestMethod]
    public async Task FindPackage_ValidSpellings_AreAccepted()
    {
        var service = CreateService();
        Assert.AreEqual("2.0.0", (await service.FindPackageAsync(" Example.Audio ", null, CancellationToken.None)).Version);
        Assert.AreEqual("2.0.0", (await service.FindPackageAsync("example.audio", "2.0.0.0", CancellationToken.None)).Version);
        Assert.AreEqual("2.0.0", (await service.FindPackageAsync(AudioV1.Id, "2.0.0+metadata", CancellationToken.None)).Version);
    }

    #endregion

    #region Two package sources

    [TestMethod]
    [DataRow(true, "2.0.0", "2.0.0", "feed B", "feed B, feed A")]
    [DataRow(true, null, "2.5.0", "feed A", "feed A, feed B")]
    [DataRow(false, "2.0.0", "2.0.0", "feed B", "feed B, feed A")]
    [DataRow(false, null, "2.5.0", "feed A", "feed B, feed A")]
    public async Task Install_TwoPackageSources_InstallsWhatTheConfirmationNamed(
        bool feedAFirst,
        string requestedVersion,
        string expectedVersion,
        string expectedSource,
        string expectedOrder)
    {
        var packageManager = CreateTwoFeedPackageManager(feedAFirst);
        var configuration = CreateConfiguration();
        var service = new PackageInstallService(packageManager, configuration);
        var package = await service.FindPackageAsync(AudioV1.Id, requestedVersion, CancellationToken.None);
        Assert.AreEqual(expectedVersion, package.Version);
        Assert.AreEqual(expectedSource, package.SourceName);
        StringAssert.Contains(
            PackageInstallService.FormatConfirmation(package),
            $"version {expectedVersion} from the package source {expectedSource}");

        var request = new PackageInstallRequest(package.Id, package.Version);
        var installManager = await PackageInstallService.CreateInstallPackageManagerAsync(
            packageManager,
            request,
            CancellationToken.None);
        Assert.AreEqual(
            expectedOrder,
            string.Join(", ", installManager.SourceRepositoryProvider.GetRepositories().Select(repository => repository.PackageSource.Name)),
            "the confirmed package source moves only when an earlier one would supply another version");
        await PackageInstallService.InstallAsync(
            installManager,
            ProjectFramework,
            configuration,
            Path.Combine(rootPath, Editor.Id + ".exe"),
            Editor,
            request,
            CancellationToken.None);

        var installed = new PackageIdentity(AudioV1.Id, NuGetVersion.Parse(expectedVersion));
        Assert.IsNotNull(installManager.PathResolver.GetInstalledPath(installed));
        Assert.AreEqual(1, Directory.GetDirectories(PackagesPath).Length, "no other version is installed");
        Assert.AreEqual(expectedVersion, ConfigurationHelper.Load(ConfigurationPath).Packages[AudioV1.Id].Version);
    }

    [TestMethod]
    public async Task Install_FirstSourceLacksTheConfirmedVersion_InstallsNothing()
    {
        // feed A comes first and has only 2.5.0, which the resolver would install for 2.0.0
        var packageManager = CreateTwoFeedPackageManager(feedAFirst: true);
        var configuration = CreateConfiguration();
        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => PackageInstallService.InstallAsync(
            packageManager,
            ProjectFramework,
            configuration,
            Path.Combine(rootPath, Editor.Id + ".exe"),
            Editor,
            new PackageInstallRequest(AudioV1.Id, "2.0.0"),
            CancellationToken.None));

        StringAssert.Contains(error.Message, "Nothing was installed");
        Assert.AreEqual(0, Directory.GetDirectories(PackagesPath).Length);
        Assert.AreEqual(0, ConfigurationHelper.Load(ConfigurationPath).Packages.Count);
    }

    [TestMethod]
    public async Task Install_NoSourceInTheWay_DependenciesResolveInTheUsualSourceOrder()
    {
        // feed A comes first and has a later version of the dependency but not the package, so
        // the confirmed feed B stays second and the dependency comes from feed A, as it does in
        // the package manager
        var feedA = Path.Combine(rootPath, "feedA");
        var feedB = Path.Combine(rootPath, "feedB");
        Directory.CreateDirectory(feedA);
        Directory.CreateDirectory(feedB);
        var laterDependency = new PackageIdentity(Dependency.Id, NuGetVersion.Parse("3.0.0"));
        AddPackage(feedA, laterDependency);
        AddPackage(feedB, Dependency);
        AddPackage(feedB, AudioV2, new PackageDependency(Dependency.Id, VersionRange.Parse("1.0.0")));
        var packageManager = CreatePackageManager(
            "DependencyFeeds.config",
            $"""<add key="feed A" value="{feedA}" /><add key="feed B" value="{feedB}" />""");
        var configuration = CreateConfiguration();
        var request = new PackageInstallRequest(AudioV2.Id, AudioV2.Version.ToNormalizedString());

        var installManager = await PackageInstallService.CreateInstallPackageManagerAsync(
            packageManager,
            request,
            CancellationToken.None);
        Assert.AreEqual(
            "feed A, feed B",
            string.Join(", ", installManager.SourceRepositoryProvider.GetRepositories().Select(repository => repository.PackageSource.Name)));
        await PackageInstallService.InstallAsync(
            installManager,
            ProjectFramework,
            configuration,
            Path.Combine(rootPath, Editor.Id + ".exe"),
            Editor,
            request,
            CancellationToken.None);

        var packages = ConfigurationHelper.Load(ConfigurationPath).Packages;
        Assert.AreEqual(AudioV2.Version.ToNormalizedString(), packages[AudioV2.Id].Version);
        Assert.AreEqual("3.0.0", packages[Dependency.Id].Version);
    }

    [TestMethod]
    public async Task CreateInstallPackageManager_VersionNoSourceHas_IsRefused()
    {
        var packageManager = CreateTwoFeedPackageManager(feedAFirst: true);
        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => PackageInstallService.CreateInstallPackageManagerAsync(
            packageManager,
            new PackageInstallRequest(AudioV1.Id, "2.1.0"),
            CancellationToken.None));
        StringAssert.Contains(error.Message, "nothing was installed");
    }

    #endregion

    #region Asking to install

    [TestMethod]
    public void RequestInstall_InstalledPackage_IsRefused()
    {
        var error = Assert.ThrowsException<InvalidOperationException>(() => CreateService().RequestInstall(Info(installedVersion: "1.0.0")));
        StringAssert.Contains(error.Message, "already installed, version 1.0.0");
    }

    [TestMethod]
    public void RequestInstall_PackageRequiringLicenceAcceptance_IsRefused()
    {
        var error = Assert.ThrowsException<InvalidOperationException>(() => CreateService().RequestInstall(Info(license: true)));
        StringAssert.Contains(error.Message, "package manager");
    }

    [TestMethod]
    public void RequestInstall_NoEditor_IsRefused()
    {
        Assert.ThrowsException<InvalidOperationException>(() => CreateService().RequestInstall(Info()));
        Assert.ThrowsException<ArgumentNullException>(() => CreateService().RequestInstall(null));
    }

    [TestMethod]
    public void Confirmation_NamesPackageVersionAndSource()
    {
        var text = PackageInstallService.FormatConfirmation(Info());
        StringAssert.Contains(text, "Example.Audio version 2.0.0");
        StringAssert.Contains(text, @"test feed (C:\feed)");
        StringAssert.Contains(text, "restarts");
    }

    [TestMethod]
    public void RequestInstall_AcceptedRequest_ClosesTheEditorOnce()
    {
        using var owner = new Form();
        var closed = new List<Form>();
        var service = CreateRequestService(owner, closed);
        var askedWindow = default(IWin32Window);
        service.ConfirmInstall = (window, package) =>
        {
            askedWindow = window;
            Assert.IsTrue(service.IsInstallPending, "the confirmation counts as pending while it is open");
            return true;
        };

        Assert.IsFalse(service.IsInstallPending);
        Assert.IsTrue(service.RequestInstall(Info()));
        Assert.AreSame(owner, askedWindow, "the dialog is owned by the editor window");
        Assert.AreEqual("Example.Audio@2.0.0", service.PendingRequest.ToString());
        Assert.IsTrue(service.IsInstallPending);
        CollectionAssert.AreEqual(new[] { owner }, closed);
    }

    [TestMethod]
    public void RequestInstall_WhileTheConfirmationIsOpen_RefusesAnotherRequest()
    {
        using var owner = new Form();
        var closed = new List<Form>();
        var service = CreateRequestService(owner, closed);
        var asked = 0;
        var nested = default(InvalidOperationException);
        service.ConfirmInstall = (window, package) =>
        {
            asked++;
            // a second request reaches the editor thread while the first dialog is open
            nested = Assert.ThrowsException<InvalidOperationException>(() => service.RequestInstall(Info()));
            return false;
        };

        Assert.IsFalse(service.RequestInstall(Info()));
        Assert.AreEqual(1, asked, "the second request never shows a dialog");
        StringAssert.Contains(nested.Message, "already asking the user to confirm a package install");
        Assert.IsFalse(service.IsInstallPending, "a declined install leaves nothing pending");
        Assert.IsNull(service.PendingRequest);
        Assert.AreEqual(0, closed.Count);
    }

    [TestMethod]
    public void RequestInstall_AfterAnAcceptedRequest_RefusesAnotherRequest()
    {
        using var owner = new Form();
        var closed = new List<Form>();
        var service = CreateRequestService(owner, closed);
        var asked = 0;
        service.ConfirmInstall = (window, package) => ++asked > 0;
        Assert.IsTrue(service.RequestInstall(Info()));

        var error = Assert.ThrowsException<InvalidOperationException>(() => service.RequestInstall(
            new PackageInstallInfo("Example.Other", "1.0.0", "test feed", @"C:\feed", null, false)));
        StringAssert.Contains(error.Message, "about to close to install Example.Audio 2.0.0");
        Assert.AreEqual(1, asked);
        Assert.AreEqual("Example.Audio@2.0.0", service.PendingRequest.ToString(), "the first request is kept");
        Assert.AreEqual(1, closed.Count);
    }

    [TestMethod]
    public void RequestInstall_WithoutTheBootstrapper_IsRefusedBeforeAnyDialog()
    {
        using var owner = new Form();
        var closed = new List<Form>();
        var service = CreateRequestService(owner, closed);
        service.CanRestart = false;
        var error = Assert.ThrowsException<InvalidOperationException>(() => service.RequestInstall(Info()));
        StringAssert.Contains(error.Message, "without the Bonsai bootstrapper");
        StringAssert.Contains(error.Message, "Tools > Manage Packages");
        Assert.IsFalse(service.IsInstallPending);
        Assert.AreEqual(0, closed.Count);
    }

    [TestMethod]
    public void RequestInstall_EditorNotAvailable_IsRefused()
    {
        var closed = new List<Form>();
        var service = CreateRequestService(owner: null, closed);
        var error = Assert.ThrowsException<InvalidOperationException>(() => service.RequestInstall(Info()));
        StringAssert.Contains(error.Message, "not available");
        Assert.IsFalse(service.IsInstallPending);
    }

    [TestMethod]
    public void ConfirmationDialog_NoSingleKeyInstalls()
    {
        using var dialog = new PackageInstallDialog(Info());
        var controls = Descendants(dialog).ToList();
        var buttons = controls.OfType<Button>().ToList();
        Assert.AreEqual(2, buttons.Count);
        var install = buttons.Single(button => button.DialogResult == DialogResult.OK);
        var cancel = buttons.Single(button => button.DialogResult == DialogResult.Cancel);

        // Enter, Escape and the focus all start on the button which does not install
        Assert.AreSame(cancel, dialog.AcceptButton);
        Assert.AreSame(cancel, dialog.CancelButton);
        Assert.AreSame(cancel, dialog.ActiveControl);
        Assert.IsTrue(cancel.TabIndex < install.TabIndex);

        // no button can be pressed with a letter key
        foreach (var button in buttons)
        {
            Assert.IsFalse(button.UseMnemonic, button.Text);
            Assert.IsFalse(button.Text.Contains('&'), button.Text);
        }

        Assert.AreEqual(FormStartPosition.CenterParent, dialog.StartPosition);
        var message = controls.OfType<Label>().Single().Text;
        StringAssert.Contains(message, "Example.Audio version 2.0.0");
        StringAssert.Contains(message, @"test feed (C:\feed)");
        StringAssert.Contains(message, "unsaved changes");
    }

    static IEnumerable<Control> Descendants(Control control)
    {
        foreach (Control child in control.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    #endregion

    #region Passing the request on

    [TestMethod]
    public void InstallRequest_RoundTripsThroughText()
    {
        var text = new PackageInstallRequest("Bonsai.Audio", "2.9.0-beta1").ToString();
        Assert.AreEqual("Bonsai.Audio@2.9.0-beta1", text);
        Assert.IsTrue(PackageInstallRequest.TryParse(text, out var request));
        Assert.AreEqual("Bonsai.Audio", request.Id);
        Assert.AreEqual("2.9.0-beta1", request.Version);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("Bonsai.Audio")]
    [DataRow("Bonsai.Audio@")]
    [DataRow("@2.9.0")]
    [DataRow("Bonsai.Audio@latest")]
    public void InstallRequest_MalformedText_IsRejected(string text)
    {
        Assert.IsFalse(PackageInstallRequest.TryParse(text, out _));
    }

    [TestMethod]
    public void InstallRequest_HostileText_IsRejected()
    {
        foreach (var text in HostileRequests)
        {
            Assert.IsFalse(PackageInstallRequest.TryParse(text, out _), text);
            Assert.IsNull(Program.GetInstallPackageArgument(text), text);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void InstallPackageArgument_RoundTripsTheEditorRequest()
    {
        string argument;
        using (AppResult.OpenWrite(null))
        {
            AppResult.SetValue(PackageInstallService.RequestKey, new PackageInstallRequest("Bonsai.Audio", "2.9.0-beta1").ToString());
            argument = Program.GetInstallPackageArgument(AppResult.GetValue(PackageInstallService.RequestKey));
        }

        Assert.AreEqual("--install-package:Bonsai.Audio@2.9.0-beta1", argument);
        Assert.IsFalse(argument.Any(character => char.IsWhiteSpace(character) || character == '"'));
        Assert.IsNull(Program.GetInstallPackageArgument(null), "an editor which left no request installs nothing");

        // the install process reads the command back the way its command line parser does
        var value = default(string);
        var parser = new CommandLineParser();
        parser.RegisterCommand("--install-package", option => value = option);
        parser.Parse(new[] { argument });
        Assert.IsTrue(PackageInstallRequest.TryParse(value, out var request));
        Assert.AreEqual("Bonsai.Audio", request.Id);
        Assert.AreEqual("2.9.0-beta1", request.Version);
    }

    [TestMethod]
    [DoNotParallelize]
    public void AppResult_KeyedValues_DoNotCollideWithTypedResults()
    {
        using (AppResult.OpenWrite(null))
        {
            AppResult.SetResult("workflow.bonsai");
            AppResult.SetValue(PackageInstallService.RequestKey, "Bonsai.Audio@2.9.0");
            Assert.AreEqual("workflow.bonsai", AppResult.GetResult<string>());
            Assert.AreEqual("Bonsai.Audio@2.9.0", AppResult.GetValue(PackageInstallService.RequestKey));
            Assert.IsNull(AppResult.GetValue("missing"));
        }
    }

    #endregion

    #region Installing

    [TestMethod]
    public async Task Install_AddsThePackageAndItsDependenciesToTheConfiguration()
    {
        var packageManager = CreatePackageManager();
        var configuration = CreateConfiguration();
        await PackageInstallService.InstallAsync(
            packageManager,
            ProjectFramework,
            configuration,
            Path.Combine(rootPath, Editor.Id + ".exe"),
            Editor,
            new PackageInstallRequest(AudioV2.Id, "2.0.0"),
            CancellationToken.None);

        Assert.IsNotNull(packageManager.PathResolver.GetInstalledPath(AudioV2));
        Assert.IsNotNull(packageManager.PathResolver.GetInstalledPath(Dependency));
        var saved = ConfigurationHelper.Load(ConfigurationPath);
        Assert.AreEqual("2.0.0", saved.Packages[AudioV2.Id].Version);
        Assert.AreEqual("1.2.0", saved.Packages[Dependency.Id].Version);
        Assert.AreEqual(0, packageManager.PackageManagerPlugins.Count, "the configuration updater is removed afterwards");
    }

    #endregion
}
