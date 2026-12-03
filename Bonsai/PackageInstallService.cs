using Bonsai.Configuration;
using Bonsai.Design;
using Bonsai.Editor;
using Bonsai.NuGet;
using NuGet.Configuration;
using NuGet.Frameworks;
using NuGet.Packaging.Core;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PackageIdValidator = NuGet.Packaging.PackageIdValidator;

namespace Bonsai
{
    /// <summary>
    /// Finds packages for plugins and closes the editor so the bootstrapper can install them,
    /// in the same way as the package manager.
    /// </summary>
    class PackageInstallService : IPackageInstallService
    {
        internal const string RequestKey = "Bonsai.PackageInstallRequest";
        internal const int CloseDelay = 1500;

        // nuget.org refuses longer version strings, and a cap keeps the command line of the
        // install process short whatever a plugin asks for
        internal const int MaxVersionLength = 64;

        readonly PackageManager packageManager;
        readonly PackageConfiguration packageConfiguration;
        bool confirmationOpen;

        public PackageInstallService(PackageManager packageManager, PackageConfiguration packageConfiguration)
        {
            this.packageManager = packageManager ?? throw new ArgumentNullException(nameof(packageManager));
            this.packageConfiguration = packageConfiguration ?? throw new ArgumentNullException(nameof(packageConfiguration));
            ConfirmInstall = PackageInstallDialog.Confirm;
            ScheduleClose = StartCloseTimer;
        }

        /// <summary>
        /// Gets or sets the editor window which owns the confirmation and closes when the user
        /// agrees to an install.
        /// </summary>
        public Form Owner { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the editor was started by the bootstrapper,
        /// which is what installs the package and starts the editor again once it closes.
        /// </summary>
        public bool CanRestart { get; set; }

        /// <summary>
        /// Gets the package the user agreed to install, or null when there is none.
        /// </summary>
        public PackageInstallRequest PendingRequest { get; private set; }

        public bool IsInstallPending
        {
            get { return confirmationOpen || PendingRequest != null; }
        }

        // Asks the user to confirm an install. Replaced in tests, which cannot show a dialog.
        internal Func<IWin32Window, PackageInstallInfo, bool> ConfirmInstall { get; set; }

        // Closes the editor a moment after the user agreed. Replaced in tests, which have no
        // message loop to run a timer.
        internal Action<Form> ScheduleClose { get; set; }

        public async Task<PackageInstallInfo> FindPackageAsync(string packageId, string version, CancellationToken cancellationToken)
        {
            packageId = ValidatePackageId(packageId);
            var requestedVersion = ParseVersion(version);
            var installed = FindInstalled(packageConfiguration, packageId);
            if (installed != null)
            {
                return new PackageInstallInfo(
                    installed.Id,
                    installed.Version ?? string.Empty,
                    sourceName: null,
                    source: null,
                    installedVersion: installed.Version ?? string.Empty,
                    requiresLicenseAcceptance: false);
            }

            var unreachable = new List<string>();
            var feeds = await GetFeedVersionsAsync(
                packageManager.SourceRepositoryProvider.GetRepositories(),
                packageId,
                unreachable,
                cancellationToken);
            var candidate = SelectVersion(feeds, packageId, requestedVersion);
            if (candidate != null)
            {
                return new PackageInstallInfo(
                    candidate.Package.Identity.Id,
                    candidate.Package.Identity.Version.ToNormalizedString(),
                    candidate.SourceName,
                    candidate.Source,
                    installedVersion: null,
                    candidate.Package.RequiresLicenseAcceptance);
            }

            if (unreachable.Count > 0)
            {
                throw new InvalidOperationException(string.Format(
                    CultureInfo.InvariantCulture,
                    "The package '{0}' was not found, and these package sources could not be reached: {1}.",
                    packageId,
                    string.Join("; ", unreachable)));
            }

            return null;
        }

        public bool RequestInstall(PackageInstallInfo package)
        {
            if (package == null)
            {
                throw new ArgumentNullException(nameof(package));
            }

            if (package.IsInstalled)
            {
                throw new InvalidOperationException(string.Format(
                    CultureInfo.InvariantCulture,
                    "The package '{0}' is already installed, version {1}.",
                    package.Id,
                    package.InstalledVersion));
            }

            if (package.RequiresLicenseAcceptance)
            {
                throw new InvalidOperationException(string.Format(
                    CultureInfo.InvariantCulture,
                    "The package '{0}' requires its licence to be accepted, which only the package manager can ask for.",
                    package.Id));
            }

            if (!CanRestart)
            {
                // Without the bootstrapper nothing would install the package or start the editor
                // again, so the user is never asked.
                throw new InvalidOperationException(string.Format(
                    CultureInfo.InvariantCulture,
                    "This editor was started without the Bonsai bootstrapper, for example with --no-boot, so it " +
                    "cannot restart to install a package. Install {0} with Tools > Manage Packages, or start " +
                    "the editor normally and ask again.",
                    package.Id));
            }

            if (confirmationOpen)
            {
                throw new InvalidOperationException(
                    "The editor is already asking the user to confirm a package install. Wait for the user to answer that dialog.");
            }

            if (PendingRequest != null)
            {
                throw new InvalidOperationException(string.Format(
                    CultureInfo.InvariantCulture,
                    "The editor is about to close to install {0} {1}, so it cannot install another package now.",
                    PendingRequest.Id,
                    PendingRequest.Version));
            }

            var owner = Owner;
            if (owner == null || owner.IsDisposed)
            {
                throw new InvalidOperationException("The editor is not available.");
            }

            bool accepted;
            confirmationOpen = true;
            try { accepted = ConfirmInstall(owner, package); }
            finally { confirmationOpen = false; }
            if (!accepted || owner.IsDisposed)
            {
                return false;
            }

            PendingRequest = new PackageInstallRequest(package.Id, package.Version);
            // The editor closes a moment later, so the caller can report the outcome first.
            ScheduleClose(owner);
            return true;
        }

        void StartCloseTimer(Form owner)
        {
            var closeTimer = new System.Windows.Forms.Timer { Interval = CloseDelay };
            closeTimer.Tick += (sender, e) =>
            {
                var timer = (System.Windows.Forms.Timer)sender;
                timer.Stop();
                timer.Dispose();
                CloseForInstall(owner);
            };
            closeTimer.Start();
        }

        void CloseForInstall(Form owner)
        {
            if (owner.IsDisposed)
            {
                return;
            }

            var editorForm = owner as EditorForm;
            if (editorForm != null) editorForm.EditorResult = Editor.EditorResult.InstallPackage;
            owner.Close();
            if (!owner.IsDisposed && (editorForm == null || editorForm.EditorResult != Editor.EditorResult.InstallPackage))
            {
                // The user cancelled the close, so nothing is installed.
                PendingRequest = null;
            }
        }

        internal static string FormatConfirmation(PackageInstallInfo package)
        {
            return string.Format(
                CultureInfo.CurrentCulture,
                "Install the package {0} version {1} from the package source {2} ({3})?{4}{4}" +
                "The editor will close, asking first about any unsaved changes. It then installs the " +
                "package with the packages it depends on, and restarts with this workflow open.",
                package.Id,
                package.Version,
                package.SourceName,
                package.Source,
                Environment.NewLine);
        }

        internal static bool IsValidPackageId(string packageId)
        {
            return !string.IsNullOrEmpty(packageId)
                && packageId.Length <= PackageIdValidator.MaxPackageIdLength
                && PackageIdValidator.IsValidPackageId(packageId);
        }

        internal static bool IsValidVersion(string version)
        {
            // the version parser forgives spaces inside the version, so the characters are
            // checked first
            return !string.IsNullOrEmpty(version)
                && version.Length <= MaxVersionLength
                && version.All(IsVersionCharacter)
                && NuGetVersion.TryParse(version, out _);
        }

        static bool IsVersionCharacter(char character)
        {
            return character is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '.' or '-' or '+';
        }

        static string ValidatePackageId(string packageId)
        {
            if (string.IsNullOrWhiteSpace(packageId))
            {
                throw new ArgumentException("A package identifier is required.", nameof(packageId));
            }

            packageId = packageId.Trim();
            if (!IsValidPackageId(packageId))
            {
                // the identifier is not repeated, because it may hold anything at all
                throw new ArgumentException(string.Format(
                    CultureInfo.InvariantCulture,
                    "The package identifier is not valid. A package identifier is at most {0} characters of " +
                    "letters, digits and underscores, with single dots or hyphens between them, for example Bonsai.Audio.",
                    PackageIdValidator.MaxPackageIdLength),
                    nameof(packageId));
            }

            return packageId;
        }

        static NuGetVersion ParseVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                return null;
            }

            version = version.Trim();
            if (!IsValidVersion(version))
            {
                throw new ArgumentException(string.Format(
                    CultureInfo.InvariantCulture,
                    "The version is not a valid package version. Give a version such as 2.9.0 or 2.9.0-beta1, " +
                    "at most {0} characters, or leave it out for the highest stable version.",
                    MaxVersionLength),
                    nameof(version));
            }

            return NuGetVersion.Parse(version);
        }

        internal static PackageReference FindInstalled(PackageConfiguration packageConfiguration, string packageId)
        {
            return packageConfiguration.Packages.FirstOrDefault(
                reference => string.Equals(reference.Id, packageId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Lists the versions of a package in each enabled package source, in the order of the
        /// package sources. A package source which cannot be reached is named in the specified list.
        /// </summary>
        internal static async Task<List<PackageFeedVersions>> GetFeedVersionsAsync(
            IEnumerable<SourceRepository> repositories,
            string packageId,
            List<string> unreachable,
            CancellationToken cancellationToken)
        {
            var feeds = new List<PackageFeedVersions>();
            foreach (var repository in repositories)
            {
                if (!repository.PackageSource.IsEnabled) continue;
                try
                {
                    var packages = await repository.GetMetadataAsync(packageId, includePrerelease: true, cancellationToken);
                    feeds.Add(new PackageFeedVersions(
                        repository.PackageSource.Name,
                        repository.PackageSource.Source,
                        packages.Select(package => new PackageVersionInfo(
                            package.Identity,
                            package.RequireLicenseAcceptance)).ToList()));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    unreachable.Add(repository.PackageSource.Name + " (" + ex.Message + ")");
                }
            }

            return feeds;
        }

        /// <summary>
        /// Chooses the package version to install. Without a requested version the highest stable
        /// version across all package sources is chosen, or the highest prerelease version when
        /// there is no stable one. The package always comes from the first package source which
        /// has the chosen version, which is the package source the install process uses.
        /// </summary>
        internal static PackageCandidate SelectVersion(
            IEnumerable<PackageFeedVersions> feeds,
            string packageId,
            NuGetVersion requestedVersion)
        {
            var candidates = (from feed in feeds
                              from package in feed.Packages
                              where string.Equals(package.Identity.Id, packageId, StringComparison.OrdinalIgnoreCase)
                              select new PackageCandidate(feed.SourceName, feed.Source, package)).ToList();
            var version = requestedVersion;
            if (version == null)
            {
                var stable = candidates.Where(candidate => !candidate.Package.Identity.Version.IsPrerelease).ToList();
                var choices = stable.Count > 0 ? stable : candidates;
                foreach (var candidate in choices)
                {
                    if (version == null || candidate.Package.Identity.Version > version)
                    {
                        version = candidate.Package.Identity.Version;
                    }
                }
            }

            return version != null
                ? candidates.FirstOrDefault(candidate => candidate.Package.Identity.Version == version)
                : null;
        }

        /// <summary>
        /// Finds the package source the package resolver takes a package from. The resolver uses
        /// the first package source with any version at or above the requested one, and installs
        /// the lowest such version from it.
        /// </summary>
        static PackageFeedVersions FindResolvingFeed(
            IEnumerable<PackageFeedVersions> feeds,
            string packageId,
            NuGetVersion version)
        {
            return feeds.FirstOrDefault(feed => feed.Packages.Any(package =>
                string.Equals(package.Identity.Id, packageId, StringComparison.OrdinalIgnoreCase) &&
                package.Identity.Version >= version));
        }

        /// <summary>
        /// Creates the package manager which installs the confirmed package. When an earlier
        /// package source would supply another version, the package source the confirmation
        /// named is moved to just before it, so the package resolver finds exactly the confirmed
        /// version. Every other package source keeps its usual order, and so does every package
        /// source when no move is needed, so dependencies resolve as they do in the package manager.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// No package source has the confirmed version of the package, so nothing can be installed.
        /// </exception>
        internal static async Task<LicenseAwarePackageManager> CreateInstallPackageManagerAsync(
            PackageManager packageManager,
            PackageInstallRequest request,
            CancellationToken cancellationToken)
        {
            var unreachable = new List<string>();
            var feeds = await GetFeedVersionsAsync(
                packageManager.SourceRepositoryProvider.GetRepositories(),
                request.Id,
                unreachable,
                cancellationToken);
            var version = NuGetVersion.Parse(request.Version);
            var candidate = SelectVersion(feeds, request.Id, version);
            if (candidate == null)
            {
                var message = string.Format(
                    CultureInfo.InvariantCulture,
                    "The package '{0} {1}' was not found in any package source, so nothing was installed.",
                    request.Id,
                    request.Version);
                if (unreachable.Count > 0)
                {
                    message += " These package sources could not be reached: " + string.Join("; ", unreachable) + ".";
                }

                throw new InvalidOperationException(message);
            }

            var resolvingFeed = FindResolvingFeed(feeds, request.Id, version);
            var packageSourceProvider = new PreferredPackageSourceProvider(
                packageManager.SourceRepositoryProvider.PackageSourceProvider,
                candidate.SourceName,
                candidate.Source,
                resolvingFeed.SourceName,
                resolvingFeed.Source);
            return new LicenseAwarePackageManager(
                packageManager.Settings,
                packageSourceProvider,
                packageManager.LocalRepository.PackageSource);
        }

        /// <summary>
        /// Installs a package and its dependencies, updating the environment configuration in
        /// the same way as the package manager. The package manager must be the one created by
        /// <see cref="CreateInstallPackageManagerAsync"/>. Nothing is installed when the package
        /// source the resolver would take the package from does not have exactly the requested
        /// version.
        /// </summary>
        internal static async Task InstallAsync(
            LicenseAwarePackageManager packageManager,
            NuGetFramework projectFramework,
            PackageConfiguration packageConfiguration,
            string editorPath,
            PackageIdentity editorPackageName,
            PackageInstallRequest request,
            CancellationToken cancellationToken)
        {
            // The resolver installs the lowest version at or above the requested one, from the
            // first package source which has any. It installs exactly the requested version only
            // when that package source has it.
            var package = new PackageIdentity(request.Id, NuGetVersion.Parse(request.Version));
            var feeds = await GetFeedVersionsAsync(
                packageManager.SourceRepositoryProvider.GetRepositories(),
                request.Id,
                new List<string>(),
                cancellationToken);
            var resolvingFeed = FindResolvingFeed(feeds, request.Id, package.Version);
            if (resolvingFeed == null || SelectVersion(new[] { resolvingFeed }, request.Id, package.Version) == null)
            {
                throw new InvalidOperationException(string.Format(
                    CultureInfo.InvariantCulture,
                    "The package '{0} {1}' is not in the package source the install would take it from, so a " +
                    "different version or a different package source could be installed instead. Nothing was installed.",
                    request.Id,
                    request.Version));
            }

            using var monitor = new PackageConfigurationUpdater(
                projectFramework,
                packageConfiguration,
                packageManager,
                editorPath,
                editorPackageName);
            await packageManager.InstallPackagesAsync(new[] { package }, projectFramework, cancellationToken);
        }
    }

    /// <summary>
    /// The package the user agreed to install, as it is passed from the closing editor to the
    /// bootstrapper and on to the process which installs it.
    /// </summary>
    sealed class PackageInstallRequest
    {
        const char Separator = '@';

        public PackageInstallRequest(string id, string version)
        {
            Id = id;
            Version = version;
        }

        public string Id { get; }

        public string Version { get; }

        public override string ToString()
        {
            return Id + Separator + Version;
        }

        /// <summary>
        /// Reads a request written by <see cref="ToString"/>. Only a valid package identifier and
        /// a valid package version are accepted, so a request read back can never hold spaces,
        /// quotes or anything else which would change the command line it is passed on.
        /// </summary>
        public static bool TryParse(string text, out PackageInstallRequest request)
        {
            request = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var separator = text.LastIndexOf(Separator);
            if (separator <= 0 || separator == text.Length - 1)
            {
                return false;
            }

            var id = text.Substring(0, separator).Trim();
            var version = text.Substring(separator + 1).Trim();
            if (!PackageInstallService.IsValidPackageId(id) || !PackageInstallService.IsValidVersion(version))
            {
                return false;
            }

            request = new PackageInstallRequest(id, version);
            return true;
        }
    }

    sealed class PackageFeedVersions
    {
        public PackageFeedVersions(string sourceName, string source, IReadOnlyList<PackageVersionInfo> packages)
        {
            SourceName = sourceName;
            Source = source;
            Packages = packages;
        }

        public string SourceName { get; }

        public string Source { get; }

        public IReadOnlyList<PackageVersionInfo> Packages { get; }
    }

    sealed class PackageVersionInfo
    {
        public PackageVersionInfo(PackageIdentity identity, bool requiresLicenseAcceptance)
        {
            Identity = identity;
            RequiresLicenseAcceptance = requiresLicenseAcceptance;
        }

        public PackageIdentity Identity { get; }

        public bool RequiresLicenseAcceptance { get; }
    }

    sealed class PackageCandidate
    {
        public PackageCandidate(string sourceName, string source, PackageVersionInfo package)
        {
            SourceName = sourceName;
            Source = source;
            Package = package;
        }

        public string SourceName { get; }

        public string Source { get; }

        public PackageVersionInfo Package { get; }
    }

    /// <summary>
    /// Lists the package sources of the environment with one of them moved to just before
    /// another, when it comes after it. Every other package source keeps its order. The package
    /// sources can be read but not changed.
    /// </summary>
    sealed class PreferredPackageSourceProvider : IPackageSourceProvider
    {
        readonly IPackageSourceProvider packageSourceProvider;
        readonly string preferredName;
        readonly string preferredSource;
        readonly string beforeName;
        readonly string beforeSource;

        public PreferredPackageSourceProvider(
            IPackageSourceProvider packageSourceProvider,
            string preferredName,
            string preferredSource,
            string beforeName,
            string beforeSource)
        {
            this.packageSourceProvider = packageSourceProvider ?? throw new ArgumentNullException(nameof(packageSourceProvider));
            this.preferredName = preferredName;
            this.preferredSource = preferredSource;
            this.beforeName = beforeName;
            this.beforeSource = beforeSource;
        }

        static bool IsSource(PackageSource packageSource, string name, string source)
        {
            return string.Equals(packageSource.Name, name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(packageSource.Source, source, StringComparison.OrdinalIgnoreCase);
        }

        public string ActivePackageSourceName => packageSourceProvider.ActivePackageSourceName;

        public string DefaultPushSource => packageSourceProvider.DefaultPushSource;

        public event EventHandler PackageSourcesChanged
        {
            add { }
            remove { }
        }

        public IEnumerable<PackageSource> LoadPackageSources()
        {
            var packageSources = packageSourceProvider.LoadPackageSources().ToList();
            var preferred = packageSources.FindIndex(packageSource => IsSource(packageSource, preferredName, preferredSource));
            var before = packageSources.FindIndex(packageSource => IsSource(packageSource, beforeName, beforeSource));
            if (preferred >= 0 && before >= 0 && preferred > before)
            {
                var packageSource = packageSources[preferred];
                packageSources.RemoveAt(preferred);
                packageSources.Insert(before, packageSource);
            }

            return packageSources;
        }

        public PackageSource GetPackageSourceByName(string name) => packageSourceProvider.GetPackageSourceByName(name);

        public PackageSource GetPackageSourceBySource(string source) => packageSourceProvider.GetPackageSourceBySource(source);

        public bool IsPackageSourceEnabled(string name) => packageSourceProvider.IsPackageSourceEnabled(name);

        public void AddPackageSource(PackageSource source) => throw new NotSupportedException();

        public void DisablePackageSource(string name) => throw new NotSupportedException();

        public void EnablePackageSource(string name) => throw new NotSupportedException();

        public void RemovePackageSource(string name) => throw new NotSupportedException();

        public void SaveActivePackageSource(PackageSource source) => throw new NotSupportedException();

        public void SavePackageSources(IEnumerable<PackageSource> sources) => throw new NotSupportedException();

        public void UpdatePackageSource(PackageSource source, bool updateCredentials, bool updateEnabled) => throw new NotSupportedException();
    }
}
