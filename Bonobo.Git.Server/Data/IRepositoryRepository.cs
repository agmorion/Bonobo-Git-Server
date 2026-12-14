using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;
using Bonobo.Git.Server.Models;

namespace Bonobo.Git.Server.Data
{
    public interface IRepositoryRepository
    {
        IList<RepositoryModel> GetAllRepositories();
        IList<RepositoryModel> GetTeamRepositories(Guid[] teamsId);
        RepositoryModel GetRepository(Guid id);
        RepositoryModel GetRepository(string Name);
        bool Create(RepositoryModel repository);
        void Update(RepositoryModel repository);
        void Delete(Guid id);
        /// <summary>Whether a top-level repository may use the name.</summary>
        bool NameIsUnique(string newName, Guid ignoreRepoId);
        /// <summary>Whether a repository in the group (null: the top level) may use the name: no other repository or group there has it.</summary>
        bool NameIsUnique(string newName, Guid ignoreRepoId, Guid? groupId);
        /// <summary>
        /// Changes a repository's name and group (null: the top level) in the store only; folders and
        /// redirects are handled by RepositoryMoveService.  Returns false if the name is taken there.
        /// </summary>
        bool SetLocation(Guid id, Guid? groupId, string name);
    }

    public static class RepositoryRepositoryExtensions
    {
        /// <summary>
        /// The repository with this id, or null.  GetRepository(Guid) throws for an unknown id (both
        /// the database and the Active Directory store), which pages that take an id from the URL
        /// turned into an error page.
        /// </summary>
        public static RepositoryModel FindRepository(this IRepositoryRepository repositories, Guid id)
        {
            try
            {
                return repositories.GetRepository(id);
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }
}
