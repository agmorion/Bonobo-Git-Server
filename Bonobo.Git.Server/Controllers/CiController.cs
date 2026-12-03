using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Mvc;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Ci.Config;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Security;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Controllers
{
    /// <summary>The Validate page: check a CI file and see the pipeline it would create (docs/design/runners.md).</summary>
    public partial class CiController : Controller
    {
        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        [Dependency]
        public IRepositoryPermissionService PermissionService { get; set; }

        [Dependency]
        public IRepositoryPathResolver PathResolver { get; set; }

        // Ci/Validate?repository=group/name&reference=master
        [WebAuthorize]
        public ActionResult Validate(string repository = null, string reference = null)
        {
            var model = new CiValidateModel { Repository = repository, Ref = reference };
            if (!string.IsNullOrEmpty(repository))
            {
                Check(model);
            }
            return Show(model);
        }

        [HttpPost]
        [WebAuthorize]
        [ValidateAntiForgeryToken]
        [ActionName("Validate")]
        public ActionResult ValidatePost(CiValidateModel model)
        {
            Check(model);
            return Show(model);
        }

        private ActionResult Show(CiValidateModel model)
        {
            model.Repositories = PermissionService.GetAllPermittedRepositories(User.Id(), RepositoryAccessLevel.Pull)
                .Select(r => PathResolver.GetFullPath(r))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return View("Validate", model);
        }

        private void Check(CiValidateModel model)
        {
            var pasted = string.IsNullOrWhiteSpace(model.Content) ? null : model.Content.Replace("\r\n", "\n");
            if (pasted != null && pasted.Length > CiCommitFileSource.MaximumFileSize)
            {
                model.Problem = Resources.Ci_Validate_TooLarge;
                return;
            }
            if (string.IsNullOrEmpty(model.Repository))
            {
                if (pasted == null)
                {
                    model.Problem = Resources.Ci_Validate_NothingToCheck;
                    return;
                }
                model.Ref = string.IsNullOrWhiteSpace(model.Ref) ? "master" : model.Ref.Trim();
                var files = new CiDictionaryFileSource(new Dictionary<string, string> { { CiConfigReader.GitLabFile, pasted } });
                Run(model, files, CiConfigReader.GitLabFile, CiContext.For("", model.Ref, model.IsTag, "push", null, null, null));
                model.PastedAs = CiConfigReader.GitLabFile;
                return;
            }

            var repository = RepositoryRepository.GetRepository(model.Repository.Trim('/'));
            if (repository == null || !PermissionService.HasPermission(User.Id(), repository.Id, RepositoryAccessLevel.Pull))
            {
                model.Problem = Resources.Ci_Validate_RepositoryNotFound;   // the same answer whether it exists or not
                return;
            }
            var fullPath = PathResolver.GetFullPath(repository);
            model.Repository = fullPath;
            try
            {
                using (var git = new LibGit2Sharp.Repository(PathResolver.GetDirectory(repository)))
                {
                    if (git.Head?.Tip == null && !git.Branches.Any())
                    {
                        model.Problem = Resources.Ci_Validate_EmptyRepository;
                        return;
                    }
                    // HEAD may name a branch that was never pushed; then validate an existing one.
                    var defaultBranch = Git.DefaultBranch.Exists(git) ? git.Head?.FriendlyName : Git.DefaultBranch.Fallback(git);
                    if (string.IsNullOrWhiteSpace(model.Ref))
                    {
                        model.Ref = defaultBranch;
                        model.IsTag = false;
                    }
                    model.Ref = model.Ref.Trim();
                    LibGit2Sharp.Commit commit = null;
                    var branch = model.IsTag ? null : git.Branches[model.Ref];
                    if (branch != null && !branch.IsRemote)
                    {
                        commit = branch.Tip;
                    }
                    else
                    {
                        var tag = git.Tags[model.Ref];
                        if (tag != null)
                        {
                            commit = tag.PeeledTarget as LibGit2Sharp.Commit;
                            model.IsTag = true;
                        }
                    }
                    if (commit == null)
                    {
                        model.Problem = string.Format(Resources.Ci_Validate_RefNotFound, fullPath, model.Ref);
                        return;
                    }
                    model.Sha = commit.Sha;
                    ICiFileSource source = new CiCommitFileSource(commit);
                    string mainFile;
                    if (pasted != null)
                    {
                        // Checked as the file that commit would use, with its includes from the commit.
                        mainFile = CiConfigReader.FindCiFile(source) ?? CiConfigReader.GitLabFile;
                        source = new CiDictionaryFileSource(new Dictionary<string, string> { { mainFile, pasted } }, source);
                        model.PastedAs = mainFile;
                    }
                    else
                    {
                        mainFile = CiConfigReader.FindCiFile(source);
                        if (mainFile == null)
                        {
                            model.Problem = string.Format(Resources.Ci_Validate_NoCiFile, fullPath, model.Ref);
                            return;
                        }
                    }
                    var context = CiContext.For(fullPath, model.Ref, model.IsTag, "push", commit.Sha, defaultBranch, commit.Message);
                    Run(model, source, mainFile, context);
                }
            }
            catch (LibGit2Sharp.LibGit2SharpException ex)
            {
                Log.Warning(ex, "CI validate: couldn't read {Repository}", fullPath);
                model.Problem = Resources.Ci_Validate_RepositoryNotFound;
            }
        }

        private static void Run(CiValidateModel model, ICiFileSource source, string mainFile, CiContext context)
        {
            model.FileName = mainFile;
            model.Result = CiConfigReader.Read(source, mainFile, context);
            if (model.Result.IsValid)
            {
                model.Plan = CiPlanner.Plan(model.Result.Config, context, source);
            }
        }
    }

    public class CiValidateModel
    {
        public string Repository { get; set; }
        public string Ref { get; set; }
        public bool IsTag { get; set; }
        [AllowHtml]
        public string Content { get; set; }

        public List<string> Repositories { get; set; } = new List<string>();
        /// <summary>Why nothing could be checked (repository or ref not found, no CI file, nothing given).</summary>
        public string Problem { get; set; }
        public string FileName { get; set; }
        /// <summary>The name the pasted text was checked as, or null if the committed file was used.</summary>
        public string PastedAs { get; set; }
        public string Sha { get; set; }
        public CiReadResult Result { get; set; }
        public CiPlan Plan { get; set; }
    }
}
