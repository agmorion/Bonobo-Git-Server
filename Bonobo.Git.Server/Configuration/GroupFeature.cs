using System;

namespace Bonobo.Git.Server.Configuration
{
    /// <summary>Groups are only available with the database membership backend, not in Active Directory mode.</summary>
    public static class GroupFeature
    {
        public static bool IsEnabled =>
            string.Equals(AuthenticationSettings.MembershipService, "internal", StringComparison.OrdinalIgnoreCase);
    }
}
