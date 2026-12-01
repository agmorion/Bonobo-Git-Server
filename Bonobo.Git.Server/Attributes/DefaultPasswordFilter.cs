using Bonobo.Git.Server.Security;
using System;
using System.Web.Mvc;
using Unity;

namespace Bonobo.Git.Server.Attributes
{
    /// <summary>
    /// Sends someone signed in to the admin account with its default password (admin) to the page
    /// that changes it, whatever page they ask for, until they have changed it.
    /// </summary>
    public class DefaultPasswordFilter : ActionFilterAttribute
    {
        [Dependency]
        public IMembershipService MembershipService { get; set; }

        public override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            if (filterContext.IsChildAction)
            {
                return;
            }
            var user = filterContext.HttpContext.User;
            // Git requests have no authenticated web identity; GitController refuses them itself.
            if (user == null || user.Identity == null || !user.Identity.IsAuthenticated)
            {
                return;
            }
            var controller = filterContext.ActionDescriptor.ControllerDescriptor.ControllerName;
            var action = filterContext.ActionDescriptor.ActionName;
            if (Is(controller, "Git")
                || (Is(controller, "Account") && Is(action, "ChangeDefaultPassword"))
                || (Is(controller, "Home") && (Is(action, "LogOff") || Is(action, "LogOn") || Is(action, "Error"))))
            {
                return;
            }
            if (!DefaultPassword.IsInUse(MembershipService, user.Id(), user.Username()))
            {
                return;
            }
            var url = new UrlHelper(filterContext.RequestContext);
            var returnUrl = filterContext.HttpContext.Request.HttpMethod == "GET" ? filterContext.HttpContext.Request.RawUrl : null;
            filterContext.Result = new RedirectResult(url.Action("ChangeDefaultPassword", "Account", new { returnUrl }));
        }

        private static bool Is(string name, string expected)
        {
            return string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);
        }
    }
}
