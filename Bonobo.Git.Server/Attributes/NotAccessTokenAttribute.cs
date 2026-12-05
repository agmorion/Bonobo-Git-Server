using System.ComponentModel.DataAnnotations;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Security;

namespace Bonobo.Git.Server
{
    /// <summary>
    /// A new password may not start with the personal access token prefix: git sign-in treats such a
    /// password as a token and never checks it as a password.
    /// </summary>
    public class NotAccessTokenAttribute : ValidationAttribute
    {
        public NotAccessTokenAttribute()
        {
            ErrorMessageResourceType = typeof(Resources);
            ErrorMessageResourceName = "Tokens_PasswordPrefix";
        }

        public override bool IsValid(object value)
        {
            return !AccessTokenService.LooksLikeToken(value as string);
        }
    }
}
