using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Models;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Web.Mvc;

namespace Bonobo.Git.Server.Attributes
{
    public class UniqueRepoNameAttribute : ValidationAttribute
    {

        protected override ValidationResult IsValid(object value, ValidationContext context)
        {
            if (value == null)
            {
                return new ValidationResult("empty repo name?");
            }

            IRepositoryRepository RepositoryRepository = DependencyResolver.Current.GetService<IRepositoryRepository>();
            var model = (RepositoryDetailModel)context.ObjectInstance;
            if (RepositoryRepository.NameIsUnique(value.ToString(), model.Id, GroupOf(RepositoryRepository, model.Id, model.GroupId)))
            {
                return ValidationResult.Success;
            }
            return new ValidationResult(Resources.Validation_Duplicate_Name);
        }

        /// <summary>
        /// The group the name must be unique in: an existing repository's own group (editing never
        /// changes it), otherwise the group chosen for a new repository.
        /// </summary>
        public static System.Guid? GroupOf(IRepositoryRepository repositories, System.Guid id, System.Guid? requestedGroup)
        {
            if (id != System.Guid.Empty)
            {
                var existing = repositories.GetAllRepositories().FirstOrDefault(r => r.Id == id);
                if (existing != null)
                {
                    return existing.GroupId;
                }
            }
            return requestedGroup;
        }
    }
}