using System.Configuration;

namespace Bonobo.Git.Server.Configuration
{
    internal class HostingEnvironmentPathResolver : IPathResolver
    {
        /// <summary>Data paths: full, relative to the application (~), or relative to the data folder.</summary>
        public string Resolve(string path) => DataFolder.Resolve(path);

        public string ResolveWithConfiguration(string configKey) => Resolve(ConfigurationManager.AppSettings[configKey]);
    }
}