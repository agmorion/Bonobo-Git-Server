using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Web;

namespace Bonobo.Git.Server.Configuration
{
    public static class AppSettings
    {
        /// <summary>
        /// The web.config switch for push auditing used before 7.4.0.  It is now the default of the Settings page's
        /// "Allow push auditing" until that page is saved; use <see cref="UserConfiguration.AuditsPushes"/>.
        /// </summary>
        public static bool IsPushAuditEnabled
        {
            get
            {
                return bool.Parse(ConfigurationManager.AppSettings["IsPushAuditEnabled"] ?? "false");
            }
        }
    }
}