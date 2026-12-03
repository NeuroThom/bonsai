using System;
using System.Threading;
using System.Threading.Tasks;

namespace Bonsai.Design
{
    /// <summary>
    /// Installs a package into the editor environment on behalf of a plugin, in the same way
    /// as the package manager, once the user has agreed in a dialog shown by the editor.
    /// </summary>
    /// <remarks>
    /// Installing a package changes the assemblies the editor loads, so the package is never
    /// installed while the editor is running. When the user agrees, the editor closes as it
    /// does before opening the package manager, which asks the user about unsaved changes.
    /// The package and its dependencies are then installed, the environment configuration is
    /// updated, and the editor starts again with the same workflow open. The package installed
    /// is exactly the version from the package source named in the dialog.
    /// </remarks>
    public interface IPackageInstallService
    {
        /// <summary>
        /// Looks up a package in the package sources of the editor environment. This method
        /// can be called from any thread.
        /// </summary>
        /// <param name="packageId">The identifier of the package.</param>
        /// <param name="version">
        /// The version to install, or <see langword="null"/> to choose the highest stable
        /// version, or the highest prerelease version when the package has no stable version.
        /// </param>
        /// <param name="cancellationToken">A token used to cancel the lookup.</param>
        /// <returns>
        /// A task whose result describes the package, or is <see langword="null"/> if no
        /// package source has the package, or the requested version of it.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// The package identifier is not a valid package identifier, or the version is not a
        /// valid package version.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// No package source could be reached.
        /// </exception>
        Task<PackageInstallInfo> FindPackageAsync(string packageId, string version, CancellationToken cancellationToken);

        /// <summary>
        /// Gets a value indicating whether the editor is already asking the user to confirm an
        /// install, or is about to close in order to install a package. While this is
        /// <see langword="true"/>, <see cref="RequestInstall"/> refuses every request. This
        /// property must be read on the editor thread.
        /// </summary>
        bool IsInstallPending { get; }

        /// <summary>
        /// Asks the user to confirm installing the specified package and, if the user agrees,
        /// closes the editor so the package can be installed and the editor started again.
        /// This method must be called on the editor thread.
        /// </summary>
        /// <param name="package">The package returned by <see cref="FindPackageAsync"/>.</param>
        /// <returns>
        /// <see langword="true"/> if the user agreed and the editor is closing in order to
        /// install the package; otherwise, <see langword="false"/>.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// The package is already installed, or it requires the user to accept a licence,
        /// which only the package manager can ask for. Also thrown, without asking the user,
        /// when <see cref="IsInstallPending"/> is <see langword="true"/>, and when the editor
        /// was started without the bootstrapper, which is what installs the package and starts
        /// the editor again.
        /// </exception>
        bool RequestInstall(PackageInstallInfo package);
    }

    /// <summary>
    /// Describes a package found by <see cref="IPackageInstallService.FindPackageAsync"/>.
    /// </summary>
    public sealed class PackageInstallInfo
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PackageInstallInfo"/> class.
        /// </summary>
        /// <param name="id">The identifier of the package, as the package source spells it.</param>
        /// <param name="version">The version which would be installed.</param>
        /// <param name="sourceName">The name of the package source which has the package.</param>
        /// <param name="source">The location of the package source.</param>
        /// <param name="installedVersion">
        /// The version of the package already in the environment, or <see langword="null"/> if
        /// the package is not installed.
        /// </param>
        /// <param name="requiresLicenseAcceptance">
        /// <see langword="true"/> if the package requires the user to accept its licence.
        /// </param>
        public PackageInstallInfo(
            string id,
            string version,
            string sourceName,
            string source,
            string installedVersion,
            bool requiresLicenseAcceptance)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Version = version ?? throw new ArgumentNullException(nameof(version));
            SourceName = sourceName;
            Source = source;
            InstalledVersion = installedVersion;
            RequiresLicenseAcceptance = requiresLicenseAcceptance;
        }

        /// <summary>
        /// Gets the identifier of the package, as the package source spells it.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// Gets the version which would be installed.
        /// </summary>
        public string Version { get; }

        /// <summary>
        /// Gets the name of the package source which has the package.
        /// </summary>
        public string SourceName { get; }

        /// <summary>
        /// Gets the location of the package source which has the package.
        /// </summary>
        public string Source { get; }

        /// <summary>
        /// Gets the version of the package already in the environment, or
        /// <see langword="null"/> if the package is not installed.
        /// </summary>
        public string InstalledVersion { get; }

        /// <summary>
        /// Gets a value indicating whether the package is already in the environment.
        /// </summary>
        public bool IsInstalled
        {
            get { return InstalledVersion != null; }
        }

        /// <summary>
        /// Gets a value indicating whether the package requires the user to accept its licence.
        /// </summary>
        public bool RequiresLicenseAcceptance { get; }
    }
}
