using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;

namespace Bonobo.Git.Server
{
    public static class Definitions
    {
        public static class Roles
        {
            public const string Administrator = "Administrator";
            public const string Member = "Member";

            /// <summary>
            /// The name pages show for a role: the Administrator role is shown as "System administrator",
            /// so that it can't be mistaken for a repository's Owners.  The stored name doesn't change.
            /// </summary>
            public static string DisplayName(string role)
            {
                return role == Administrator ? App_GlobalResources.Resources.Role_SystemAdministrator : role;
            }
        }
    }
}