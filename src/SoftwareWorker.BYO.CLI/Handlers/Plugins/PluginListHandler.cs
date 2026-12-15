using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.CLI.Integrations.NuGet;
using SoftwareWorker.BYO.CLI.Service;
using Spectre.Console;
using System.Globalization;

namespace SoftwareWorker.BYO.CLI.Handlers.Plugins
{
    [Command("plugins", "Custom plugin management")]
    [Command("list", "List the BYO CLI plugins available in the configured package sources", Level = 2)]
    internal sealed class PluginListHandler : BaseCommandHandler
    {
        private const string PackageIdPrefix = "BYO.Plugin.";
        private const string NuGetOrgOwner = "softwareworkercom";

        public override async Task ExecuteAsync()
        {
            var sources = PluginSourceService.GetSources();

            if (sources.Count == 0)
            {
                UserInterfaceService.ShowWarning($"No package sources are configured. Add one to the '{SystemConstants.SYSTEM_PluginSources}' setting or set '{SystemConstants.SYSTEM_PluginSourcesUseNuGetOrg}' to true.");
                return;
            }

            var plugins = await GetPluginsAsync(sources);

            if (plugins.Count == 0)
            {
                UserInterfaceService.ShowWarning($"No plugins found in {string.Join(", ", sources.Select(source => source.Name))}.");
                return;
            }

            var table = new Table()
                .Border(TableBorder.Rounded)
                .BorderColor(Color.Cyan)
                .AddColumn("[bold]Package[/]")
                .AddColumn("[bold]Latest[/]")
                .AddColumn("[bold]Published[/]")
                .AddColumn("[bold]Source[/]")
                .AddColumn("[bold]Description[/]");

            foreach (var plugin in plugins)
            {
                table.AddRow(
                    Markup.Escape(plugin.Id),
                    Markup.Escape(plugin.Version),
                    plugin.Published == null ? "[grey]-[/]" : plugin.Published.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Markup.Escape(plugin.Source),
                    string.IsNullOrWhiteSpace(plugin.Description) ? "[grey]-[/]" : Markup.Escape(plugin.Description));
            }

            UserInterfaceService.ShowTable(table);
            UserInterfaceService.ShowGrey($"Total plugins: {plugins.Count}");
        }

        private static async Task<List<ExtensionPackage>> GetPluginsAsync(IReadOnlyList<IPluginPackageSource> sources)
        {
            var found = new List<(IPluginPackageSource Source, PluginPackageInfo Package)>();

            foreach (var source in sources)
            {
                var result = await source.SearchAsync(PackageIdPrefix);

                if (!result.Succeeded)
                {
                    UserInterfaceService.ShowWarning($"Source '{source.Name}' could not be searched: {result.Error}");
                    continue;
                }

                found.AddRange(result.Packages
                    .Where(package => !IsNuGetOrg(source) || IsOwnedBySoftwareWorker(package.Owners))
                    .Select(package => (source, package)));
            }

            // Dates come from a request each, so they are asked for only after the owner filter and all at once.
            var published = await Task.WhenAll(found.Select(entry => entry.Source.GetPublishedAsync(entry.Package.Id, entry.Package.Version)));

            return found
                .Select((entry, position) => new ExtensionPackage(entry.Package.Id, entry.Package.Version, entry.Package.Description, entry.Source.Name, published[position]))
                .OrderBy(plugin => plugin.Id, StringComparer.OrdinalIgnoreCase)
                .ThenBy(plugin => plugin.Source, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Anyone can publish a BYO.Plugin.* package on NuGet.org, so only packages owned by SoftwareWorker
        /// are listed from there. Other sources were configured by the user and are listed in full.
        /// </summary>
        private static bool IsNuGetOrg(IPluginPackageSource source)
        {
            return source.Location.TrimEnd('/').Equals(PluginSourceService.NuGetOrgServiceIndex, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsOwnedBySoftwareWorker(IReadOnlyList<string> owners)
        {
            return owners.Any(owner => owner.Equals(NuGetOrgOwner, StringComparison.OrdinalIgnoreCase));
        }

        private sealed record ExtensionPackage(string Id, string Version, string Description, string Source, DateTimeOffset? Published);
    }
}
