using Bonobo.Git.Server.Helpers;
using System.Web.Optimization;

namespace Bonobo.Git.Server.App_Start
{
    public class BundleConfig
    {
        // For more information on bundling, visit http://go.microsoft.com/fwlink/?LinkId=301862
        public static void RegisterBundles(BundleCollection bundles)
        {
           
            bundles.Add(new ScriptBundle("~/bundledJs")
                .Include("~/Scripts/jquery-{version}.js")
                .Include("~/Scripts/jquery.validate*", "~/Content/uni/js/uni-form-validation.jquery.js", "~/Scripts/MicrosoftAjax.js", "~/Scripts/MicrosoftMvcAjax.js")
                .Include("~/Scripts/highlight.pack.js")
                .Include("~/Scripts/CodeLines.js")
                .Include("~/Scripts/clipboard.min.js"));

            // A plain Bundle, not a StyleBundle: its minifier (WebGrease) predates CSS custom properties
            // (theme.css) and fails on them.  Pure and Font Awesome are already minified.
            bundles.Add(new Bundle("~/Content/bundledCss")
                .Include("~/Content/components/pure/pure-min.css", new CssRewriteUrlTransformWrapper())
                .Include("~/Content/components/font-awesome/css/font-awesome.min.css", new CssRewriteUrlTransformWrapper())
                // theme.css replaces highlight.js's github.css: the code colours follow the light and dark themes.
                .Include("~/Content/fonts.css", "~/Content/theme.css", "~/Content/layout.css", "~/Content/site.css"));
        }
    }
}