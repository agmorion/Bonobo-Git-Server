using System;
using System.Collections.Concurrent;

namespace Bonobo.Git.Server.Security
{
    /// <summary>
    /// A new installation has the account admin with the password admin.  While that account still
    /// has that password, its owner must change it before using the site (DefaultPasswordFilter),
    /// and git requests made with it are refused (GitController).  The answer is cached per user,
    /// since checking a password is deliberately slow; changing or setting a password forgets it.
    /// Not used in Active Directory mode, where Bonobo doesn't manage passwords.
    /// </summary>
    public static class DefaultPassword
    {
        public const string Username = "admin";
        public const string Password = "admin";

        private static readonly ConcurrentDictionary<Guid, bool> InUseByUser = new ConcurrentDictionary<Guid, bool>();

        public static bool IsInUse(IMembershipService membership, Guid userId, string username)
        {
            if (membership == null || userId == Guid.Empty || !string.Equals(username, Username, StringComparison.OrdinalIgnoreCase) || membership.IsReadOnly())
            {
                return false;
            }
            return InUseByUser.GetOrAdd(userId, id => membership.ValidateUser(Username, Password) == ValidationResult.Success);
        }

        public static void Forget(Guid userId)
        {
            bool ignored;
            InUseByUser.TryRemove(userId, out ignored);
        }

        public static void ForgetAll()
        {
            InUseByUser.Clear();
        }
    }
}
