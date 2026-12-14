using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Helpers;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using MimeTypes;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Mvc;
using Unity;

namespace Bonobo.Git.Server.Controllers
{
    public class RepositoryController : Controller
    {
        [Dependency]
        public ITeamRepository TeamRepository { get; set; }

        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        /// <summary>For pipeline status icons; may be missing in tests.</summary>
        [Dependency]
        public Ci.CiService Ci { get; set; }

        [Dependency]
        public IMembershipService MembershipService { get; set; }

        [Dependency]
        public IRepositoryPermissionService RepositoryPermissionService { get; set; }

        [Dependency]
        public IAuthenticationProvider AuthenticationProvider { get; set; }

        [Dependency]
        public IRepositoryPathResolver PathResolver { get; set; }

        /// <summary>Null in Active Directory mode, where repositories have no groups.</summary>
        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        [OptionalDependency]
        public IRepositoryRedirectRepository RedirectRepository { get; set; }

        [Dependency]
        public RepositoryMoveService Mover { get; set; }

        /// <summary>
        /// Repository pages show a breadcrumb trail of the repository's groups (see _RepositoryLayout).
        /// </summary>
        protected override void OnActionExecuted(ActionExecutedContext filterContext)
        {
            base.OnActionExecuted(filterContext);
            if (GroupRepository == null || !(filterContext.Result is ViewResultBase))
            {
                return;
            }
            Guid id;
            var raw = RouteData.Values["id"] as string ?? Request.QueryString["id"];
            if (!Guid.TryParse(raw, out id))
            {
                return;
            }
            var repository = RepositoryRepository.GetAllRepositories().FirstOrDefault(r => r.Id == id);
            if (repository != null)
            {
                // File pages use Model.Name for the file, so the trail gets the repository name here.
                ViewBag.RepositoryName = repository.Name;
                if (repository.GroupId.HasValue)
                {
                    ViewBag.GroupTrail = GroupRepository.GetAncestry(repository.GroupId.Value);
                }
            }
        }

        // ---- Where the current user may create repositories ----

        private bool CanCreateIn(Guid? groupId)
        {
            if (!groupId.HasValue)
            {
                return RepositoryPermissionService.HasCreatePermission(User.Id());
            }
            return GroupRepository != null && GroupRepository.GetGroup(groupId.Value) != null &&
                RepositoryPermissionService.HasGroupPermission(User.Id(), groupId.Value, GroupRole.Maintainer);
        }

        private bool CanCreateAnywhere()
        {
            return RepositoryPermissionService.HasCreatePermission(User.Id()) ||
                RepositoryPermissionService.GetGroupRoles(User.Id()).Values.Any(r => r >= GroupRole.Maintainer);
        }

        /// <summary>The top level (if allowed) and every group where the user is Maintainer or higher, by full path.</summary>
        private List<SelectListItem> CreatableGroups(Guid? selected)
        {
            var items = new List<SelectListItem>();
            if (RepositoryPermissionService.HasCreatePermission(User.Id()))
            {
                items.Add(new SelectListItem { Value = "", Text = Resources.Group_Repository_TopLevel, Selected = !selected.HasValue });
            }
            if (GroupRepository != null)
            {
                var roles = RepositoryPermissionService.GetGroupRoles(User.Id());
                items.AddRange(GroupRepository.GetAllGroups()
                    .Where(g => roles.ContainsKey(g.Id) && roles[g.Id] >= GroupRole.Maintainer)
                    .Select(g => new SelectListItem { Value = g.Id.ToString(), Text = GroupRepository.GetFullPath(g.Id), Selected = g.Id == selected })
                    .OrderBy(i => i.Text, StringComparer.CurrentCultureIgnoreCase));
            }
            return items;
        }

        [WebAuthorize]
        public ActionResult Index(string sortGroup = null, string searchString = null)
        {
            var firstList = this.GetIndexModel();
            ViewBag.CanCreate = CanCreateAnywhere();
            if (!string.IsNullOrEmpty(searchString))
            {
                var search = searchString.ToLower();
                firstList = firstList.Where(a => a.Name.ToLower().Contains(search) ||
                                            (a.FullPath != null && a.FullPath.ToLower().Contains(search)) ||
                                            (!string.IsNullOrEmpty(a.Group) && a.Group.ToLower().Contains(search)) ||
                                            (!string.IsNullOrEmpty(a.Description) && a.Description.ToLower().Contains(search)))
                                            .AsEnumerable();
            }

            foreach (var item in firstList)
            {
                SetGitUrls(item);
            }
            var list = firstList
                    // With groups, labels are converted at startup and the list is a single one.
                    .GroupBy(x => GroupRepository != null ? "" : x.Group)
                    .OrderBy(x => x.Key, string.IsNullOrEmpty(sortGroup) || sortGroup.Equals("ASC"))
                    .ToDictionary(x => x.Key ?? string.Empty, x => x.ToArray());

            return View(list);
        }

        [WebAuthorizeRepository(RequiresRepositoryAdministrator = true)]
        public ActionResult Edit(Guid id)
        {
            var repository = RepositoryRepository.GetRepository(id);
            var model = ConvertRepositoryModel(repository, User);
            PopulateCheckboxListData(ref model);
            PopulateBranches(model, overwrite: true);
            ViewBag.CanRename = CanMoveFrom(repository);
            return View(model);
        }

        /// <summary>The branches for the Edit page's "Default branch" list (none if the folder can't be read).</summary>
        private void PopulateBranches(RepositoryDetailModel model, bool overwrite)
        {
            if (model == null) return;
            try
            {
                var repository = RepositoryRepository.GetRepository(model.Id);
                if (repository == null) return;
                var branches = DefaultBranch.Branches(PathResolver.GetDirectory(repository), out var current);
                model.Branches = branches.Count > 0 ? branches : null;
                if (overwrite || string.IsNullOrEmpty(model.DefaultBranch)) model.DefaultBranch = current;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Reading the branches of repository {Id} failed", model.Id);
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorizeRepository(RequiresRepositoryAdministrator = true)]
        public ActionResult Edit(RepositoryDetailModel model)
        {
            if (ModelState.IsValid)
            {
                var existingRepo = RepositoryRepository.GetRepository(model.Id);
                var currentUserIsInAdminList = model.PostedSelectedAdministrators != null && model.PostedSelectedAdministrators.Contains(User.Id());
                // Group Maintainers and Owners administer the repository through their group role,
                // so they don't have to be in its own administrator list.
                var administersThroughGroup = existingRepo.GroupId.HasValue &&
                    RepositoryPermissionService.HasGroupPermission(User.Id(), existingRepo.GroupId.Value, GroupRole.Maintainer);
                if (currentUserIsInAdminList || administersThroughGroup || User.IsInRole(Definitions.Roles.Administrator))
                {
                    var repoModel = ConvertRepositoryDetailModel(model);
                    if (GroupRepository != null)
                    {
                        // Labels can no longer be set; keep whatever is stored.
                        repoModel.Group = existingRepo.Group;
                    }
                    // A rename moves the folder and leaves a redirect from the old git URL, so it needs
                    // the same permission as moving the repository.
                    var renaming = existingRepo.Name != repoModel.Name;
                    var mayRename = !renaming || CanMoveFrom(existingRepo);
                    var renamed = !mayRename ? MoveResult.NotFound
                        : renaming ? Mover.MoveRepository(existingRepo.Id, existingRepo.GroupId, repoModel.Name) : MoveResult.Success;
                    if (!mayRename)
                    {
                        ModelState.AddModelError("Name", Resources.BatchMove_NotAllowed);
                    }
                    else if (renamed == MoveResult.Success)
                    {
                        try
                        {
                            RepositoryRepository.Update(repoModel);
                            if (!string.IsNullOrEmpty(model.DefaultBranch))
                            {
                                bool set;
                                try
                                {
                                    // After a rename the folder has moved, so look it up again.
                                    set = DefaultBranch.Set(PathResolver.GetDirectory(RepositoryRepository.GetRepository(model.Id)), model.DefaultBranch);
                                }
                                catch (Exception ex)
                                {
                                    // E.g. HEAD locked by a push at the same moment; the other settings are saved.
                                    Serilog.Log.Warning(ex, "Setting the default branch of repository {Id} failed", model.Id);
                                    set = false;
                                }
                                if (!set)
                                {
                                    ModelState.AddModelError("DefaultBranch", Resources.Repository_DefaultBranch_Missing);
                                }
                            }
                            ViewBag.UpdateSuccess = ModelState.IsValid;
                        }
                        catch (System.Data.Entity.Infrastructure.DbUpdateException ex)
                        {
                            Serilog.Log.Error(ex, "Updating repository {Id} failed", existingRepo.Id);
                            if (existingRepo.Name != repoModel.Name)
                            {
                                // Undo the rename, so the name and folder match the other settings again.
                                Mover.MoveRepository(existingRepo.Id, existingRepo.GroupId, existingRepo.Name);
                            }
                            ModelState.AddModelError("", Resources.Repository_Edit_Fail);
                        }
                    }
                    else
                    {
                        ModelState.AddModelError("Name", MoveMessage(renamed, Mover.BlockedOldPath));
                    }
                }
                else
                {
                    ModelState.AddModelError("Administrators", Resources.Repository_Edit_CantRemoveYourself);
                }
            }
            PopulateCheckboxListData(ref model);
            PopulateBranches(model, overwrite: false);
            var current = RepositoryRepository.GetRepository(model.Id);
            ViewBag.CanRename = current != null && CanMoveFrom(current);
            return View(model);
        }

        public static string MoveMessage(MoveResult result, string blockedOldPath = null)
        {
            return BatchMoveService.MoveMessage(result, blockedOldPath);
        }

        // ---- Moving and old paths ----

        /// <summary>
        /// A new repository at another repository's old path would take over its redirect, and clones
        /// that still use the old URL would reach the new repository.  Only system administrators may
        /// do that, after confirming; everyone else is refused.  Returns false with a model error.
        /// </summary>
        private bool OldPathAllowed(RepositoryDetailModel model)
        {
            if (RedirectRepository == null)
            {
                return true;
            }
            var fullPath = PathResolver.GetFullPath(new RepositoryModel { Name = model.Name, GroupId = model.GroupId });
            var movedId = RedirectRepository.Find(fullPath);
            if (!movedId.HasValue)
            {
                return true;
            }
            if (!User.IsInRole(Definitions.Roles.Administrator))
            {
                ModelState.AddModelError("", string.Format(Resources.Repository_Create_OldPathRefused, fullPath));
                return false;
            }
            if (string.Equals(model.TakeOverOldPath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                Serilog.Log.Information("Repository: {User} took over the old path {OldPath} of repository {Id}", User.Username(), fullPath, movedId.Value);
                return true;
            }
            var moved = RepositoryRepository.GetRepository(movedId.Value);
            ModelState.AddModelError("", string.Format(Resources.Repository_Create_OldPathWarning, fullPath, moved == null ? "?" : PathResolver.GetFullPath(moved)));
            ViewBag.OfferTakeOver = fullPath;
            return false;
        }

        /// <summary>
        /// Moving a repository out of its place needs Owner on its group, as in GitLab, or for a
        /// top-level repository the right to administer it.
        /// </summary>
        private bool CanMoveFrom(RepositoryModel repository)
        {
            return repository.GroupId.HasValue
                ? RepositoryPermissionService.HasGroupPermission(User.Id(), repository.GroupId.Value, GroupRole.Owner)
                : RepositoryPermissionService.HasPermission(User.Id(), repository.Id, RepositoryAccessLevel.Administer);
        }

        [WebAuthorizeRepository(RequiresRepositoryAdministrator = true)]
        public ActionResult Move(Guid id)
        {
            var repository = RepositoryRepository.GetRepository(id);
            if (!CanMoveFrom(repository))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            return View(MoveModel(repository, null, null));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorizeRepository(RequiresRepositoryAdministrator = true)]
        public ActionResult Move(Guid id, Guid? destinationGroupId)
        {
            var repository = RepositoryRepository.GetRepository(id);
            if (!CanMoveFrom(repository) || !CanCreateIn(destinationGroupId))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            var result = Mover.MoveRepository(id, destinationGroupId);
            if (result == MoveResult.Success)
            {
                TempData["MoveSuccess"] = true;
                return RedirectToAction("Detail", new { id });
            }
            return View(MoveModel(repository, destinationGroupId, MoveMessage(result, Mover.BlockedOldPath)));
        }

        private RepositoryMoveModel MoveModel(RepositoryModel repository, Guid? selected, string error)
        {
            var destinations = CreatableGroups(selected ?? repository.GroupId)
                .Where(g => g.Value != (repository.GroupId.HasValue ? repository.GroupId.Value.ToString() : ""))
                .ToList();
            if (!destinations.Any(d => d.Selected) && destinations.Count > 0)
            {
                destinations[0].Selected = true;
            }
            return new RepositoryMoveModel
            {
                Id = repository.Id,
                Name = repository.Name,
                FullPath = PathResolver.GetFullPath(repository),
                Destinations = destinations,
                Error = error,
            };
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorizeRepository(RequiresRepositoryAdministrator = true)]
        public ActionResult RemoveOldPath(Guid id, string oldPath)
        {
            // The same people who may move the repository: Owner on its group, or an administrator of a top-level repository.
            if (!CanMoveFrom(RepositoryRepository.GetRepository(id)))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            if (RedirectRepository != null && !string.IsNullOrEmpty(oldPath) && RedirectRepository.Find(oldPath) == id)
            {
                RedirectRepository.Remove(oldPath);
                Serilog.Log.Information("Repository {Id}: {User} removed the redirect from {OldPath}", id, User.Username(), oldPath);
            }
            return RedirectToAction("Detail", new { id });
        }

        [WebAuthorize]
        public ActionResult Create(Guid? groupId)
        {
            if (groupId.HasValue ? !CanCreateIn(groupId) : !CanCreateAnywhere())
            {
                return RedirectToAction("Unauthorized", "Home");
            }

            // Without the top-level permission, default to the first group the user may use.
            var groups = CreatableGroups(groupId);
            if (!groupId.HasValue && groups.Count > 0 && groups[0].Value != "")
            {
                groupId = Guid.Parse(groups[0].Value);
                groups[0].Selected = true;
            }
            var model = new RepositoryDetailModel
            {
                Administrators = new UserModel[] { MembershipService.GetUserModel(User.Id()) },
                GroupId = groupId,
                AvailableGroups = groups,
            };
            PopulateCheckboxListData(ref model);
            return View(model);
        }

        [HttpPost]
        [WebAuthorize]
        [ValidateAntiForgeryToken]
        public ActionResult Create(RepositoryDetailModel model)
        {
            if (model == null || !CanCreateIn(model.GroupId))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            model.AvailableGroups = CreatableGroups(model.GroupId);

            if (model != null && !String.IsNullOrEmpty(model.Name))
            {
                model.Name = Regex.Replace(model.Name, @"\s", "");
            }

            if (model != null && String.IsNullOrEmpty(model.Name))
            {
                ModelState.AddModelError("Name", Resources.Repository_Create_NameFailure);
            }
            else if (!PathResolver.IsUsable(PathResolver.GetFullPath(new RepositoryModel { Name = model.Name, GroupId = model.GroupId })))
            {
                // The folder would be longer than Windows allows.
                ModelState.AddModelError("Name", Resources.Path_TooLong);
            }
            else if (OldPathAllowed(model) && ModelState.IsValid)
            {

                var repo_model = ConvertRepositoryDetailModel(model);
                if (RepositoryRepository.Create(repo_model))
                {
                    string path = PathResolver.GetDirectory(repo_model);
                    if (!Directory.Exists(path))
                    {
                        LibGit2Sharp.Repository.Init(path, true);
                        TempData["CreateSuccess"] = true;
                        TempData["SuccessfullyCreatedRepositoryName"] = model.Name;
                        TempData["SuccessfullyCreatedRepositoryId"] = repo_model.Id;
                        return RedirectToAction("Index");
                    }
                    else
                    {
                        RepositoryRepository.Delete(repo_model.Id);
                        ModelState.AddModelError("", Resources.Repository_Create_DirectoryExists);
                    }
                }
                else
                {
                    ModelState.AddModelError("", Resources.Repository_Create_Failure);
                }
            }
            PopulateCheckboxListData(ref model);
            return View(model);
        }

        [WebAuthorizeRepository(RequiresRepositoryAdministrator = true)]
        public ActionResult Delete(Guid id)
        {
            return View(ConvertRepositoryModel(RepositoryRepository.GetRepository(id), User));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorizeRepository(RequiresRepositoryAdministrator = true)]
        public ActionResult Delete(RepositoryDetailModel model)
        {
            if (model != null)
            {
                var repo = RepositoryRepository.GetRepository(model.Id);
                string path = PathResolver.GetDirectory(repo);
                if (Directory.Exists(path))
                {
                    DeleteFileSystemInfo(new DirectoryInfo(path));
                }
                RepositoryRepository.Delete(repo.Id);
                TempData["DeleteSuccess"] = true;
            }
            return RedirectToAction("Index");
        }

        [WebAuthorizeRepository]
        public ActionResult Detail(Guid id)
        {
            ViewBag.ID = id;

            var repo = RepositoryRepository.GetRepository(id);
            var model = ConvertRepositoryModel(repo, User);
            if (model != null)
            {
                model.IsCurrentUserAdministrator = RepositoryPermissionService.HasPermission(User.Id(), model.Id, RepositoryAccessLevel.Administer);
                model.CanMove = model.IsCurrentUserAdministrator && CanMoveFrom(repo);
                model.OldPaths = RedirectRepository == null ? new List<string>() : RedirectRepository.GetForRepository(id).Select(r => r.OldPath).ToList();
                SetGitUrls(model);
            }
            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                string defaultReferenceName;
                browser.BrowseTree(null, null, out defaultReferenceName);
                RouteData.Values.Add("encodedName", defaultReferenceName);
                var refs = PopulateRefPipelines(id);
                Data.CiPipeline latest = null;
                if (refs != null && defaultReferenceName != null && refs.TryGetValue(Bonobo.Git.Server.Ci.CiService.RefKey(defaultReferenceName, false), out latest))
                {
                    ViewData["ciDefault"] = latest;
                    ViewData["ciDefaultRef"] = defaultReferenceName;
                }
            }

            return View(model);
        }

        /// <summary>
        /// Construct the URLs for the repository
        /// (This code extracted from the view)
        /// </summary>
        void SetGitUrls(RepositoryDetailModel model)
        {
            string serverAddress = System.Configuration.ConfigurationManager.AppSettings["GitServerPath"]
                                   ?? string.Format("{0}://{1}{2}{3}/",
                                       Request.Url.Scheme,
                                       Request.Url.Host,
                                       (Request.Url.IsDefaultPort ? "" : (":" + Request.Url.Port)),
                                       Request.ApplicationPath == "/" ? "" : Request.ApplicationPath
                                       );

            var fullPath = model.FullPath ?? model.Name;
            model.GitUrl = String.Concat(serverAddress, fullPath, ".git");
            if (User.Identity.IsAuthenticated)
            {
                model.PersonalGitUrl =
                    String.Concat(serverAddress.Replace("://", "://" + Uri.EscapeDataString(User.Username()) + "@"), fullPath, ".git");
            }
        }

        [WebAuthorizeRepository]
        public ActionResult Tree(Guid id, string encodedName, string encodedPath)
        {
            bool includeDetails = Request.IsAjaxRequest();

            ViewBag.ID = id;
            var name = PathEncoder.Decode(encodedName);
            var path = PathEncoder.Decode(encodedPath);

            var repo = RepositoryRepository.GetRepository(id);

            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                string referenceName;
                var tree = browser.BrowseTree(name, path, out referenceName, includeDetails);
                if (tree == null)
                {
                    // No such folder (e.g. a README link to one that isn't there).
                    return HttpNotFound();
                }
                var files = tree.ToList();

                var readmeName = MarkdownRenderer.FindReadme(files.Where(x => !x.IsTree && !x.IsLink).Select(x => x.Name));
                var readme = readmeName == null ? null : files.First(x => !x.IsTree && !x.IsLink && x.Name == readmeName);
                string readmeTxt = string.Empty;
                if (readme != null && !includeDetails)
                {
                    string readmeReferenceName;
                    var blob = browser.BrowseBlob(name, readme.Path, out readmeReferenceName);
                    if (blob != null && blob.IsText)
                    {
                        readmeTxt = blob.Text;
                    }
                }
                var model = new RepositoryTreeModel
                {
                    Name = repo.Name,
                    Branch = name ?? referenceName,
                    Path = path,
                    Readme = readmeTxt,
                    ReadmeName = readme != null ? readme.Name : null,
                    ReadmePath = readme != null ? readme.Path : null,
                    ReadmeIsMarkdown = readme != null && MarkdownRenderer.IsMarkdownFile(readme.Name),
                    Logo = new RepositoryLogoDetailModel(repo.Logo),
                    Files = files.OrderByDescending(i => i.IsTree).ThenBy(i => i.Name)
                };

                if (includeDetails)
                {
                    return Json(model, JsonRequestBehavior.AllowGet);
                }
                else
                {
                    PopulateBranchesData(browser, referenceName);
                    PopulateAddressBarData(path);
                    return View(model);
                }
            }
        }

        [WebAuthorizeRepository]
        public ActionResult Blob(Guid id, string encodedName, string encodedPath)
        {
            ViewBag.ID = id;
            var repo = RepositoryRepository.GetRepository(id);
            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                var name = PathEncoder.Decode(encodedName);
                var path = PathEncoder.Decode(encodedPath);
                string referenceName;
                var model = browser.BrowseBlob(name, path, out referenceName);
                if (model == null)
                {
                    if (browser.IsDirectory(name, path))
                    {
                        return RedirectToAction("Tree", new { id, encodedName, encodedPath });
                    }
                    return HttpNotFound();
                }
                model.Logo = new RepositoryLogoDetailModel(repo.Logo);
                PopulateBranchesData(browser, referenceName);
                PopulateAddressBarData(path);

                return View(model);
            }
        }

        [WebAuthorizeRepository]
        public ActionResult Raw(Guid id, string encodedName, string encodedPath, bool display = false)
        {
            ViewBag.ID = id;

            var repo = RepositoryRepository.GetRepository(id);
            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                var name = PathEncoder.Decode(encodedName);
                var path = PathEncoder.Decode(encodedPath);
                string referenceName;
                var model = browser.BrowseBlob(name, path, out referenceName);
                if (model == null)
                {
                    return HttpNotFound();
                }
                model.Logo = new RepositoryLogoDetailModel(repo.Logo);

                if (!display)
                {
                    return File(model.Data, "application/octet-stream", model.Name);
                }
                // Check for images first: the text detection accepts some binary files (e.g. small PNGs).
                if (model.IsImage)
                {
                    return File(model.Data, MimeTypeMap.GetMimeType(Path.GetExtension(model.Name.ToLower())), model.Name);
                }
                if (model.IsText)
                {
                    return Content(model.Text, "text/plain", model.Encoding);
                }
            }

            return HttpNotFound();
        }

        [WebAuthorizeRepository]
        public ActionResult Blame(Guid id, string encodedName, string encodedPath)
        {
            ViewBag.ID = id;
            ViewBag.ShowShortMessageOnly = true;
            var repo = RepositoryRepository.GetRepository(id);
            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                var name = PathEncoder.Decode(encodedName);
                var path = PathEncoder.Decode(encodedPath);
                string referenceName;
                var model = browser.GetBlame(name, path, out referenceName);
                if (model == null)
                {
                    return HttpNotFound();
                }
                model.Logo = new RepositoryLogoDetailModel(repo.Logo);
                PopulateBranchesData(browser, referenceName);
                PopulateAddressBarData(path);

                return View(model);
            }
        }

        [WebAuthorizeRepository]
        public ActionResult Download(Guid id, string encodedName, string encodedPath)
        {
            var name = PathEncoder.Decode(encodedName);
            var path = PathEncoder.Decode(encodedPath);
            var repo = RepositoryRepository.GetRepository(id);
            // Check before the headers go out: once the zip is being written, an error can't be reported.
            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                string checkedName;
                if (browser.BrowseTree(name, path, out checkedName) == null)
                {
                    return HttpNotFound();
                }
            }

            Response.BufferOutput = false;
            Response.Charset = "";
            Response.ContentType = "application/zip";
            string headerValue = ContentDispositionUtil.GetHeaderValue((name ?? repo.Name) + ".zip");
            Response.AddHeader("Content-Disposition", headerValue);

            // Written as it is made: the response isn't buffered and the zip format allows that
            // (sizes follow each file).  Names are UTF-8, flagged as such, where they aren't plain ASCII.
            using (var outputZip = new ZipArchive(new PositionCountingStream(Response.OutputStream), ZipArchiveMode.Create, leaveOpen: true))
            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                AddTreeToZip(browser, name, path, outputZip);
            }

            return new EmptyResult();
        }

        /// <summary>
        /// The response stream can't seek and won't tell its position, but .NET Framework's ZipArchive asks
        /// for the position even then; this answers with the number of bytes written.
        /// </summary>
        private sealed class PositionCountingStream : Stream
        {
            private readonly Stream output;
            private long written;

            public PositionCountingStream(Stream output)
            {
                this.output = output;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                output.Write(buffer, offset, count);
                written += count;
            }

            public override long Position
            {
                get { return written; }
                set { throw new NotSupportedException(); }
            }

            public override bool CanRead { get { return false; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return true; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override void Flush() { output.Flush(); }
            public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
        }

        /// <summary>Entries are named branch/folder/file, as before; a submodule is an empty folder.</summary>
        private static string ZipEntryName(string treeName, string path)
        {
            return (treeName + "/" + path).Replace('\\', '/');
        }

        private static void AddTreeToZip(RepositoryBrowser browser, string name, string path, ZipArchive outputZip)
        {
            string referenceName;
            var treeNode = browser.BrowseTree(name, path, out referenceName) ?? Enumerable.Empty<RepositoryTreeDetailModel>();

            foreach (var item in treeNode)
            {
                if (item.IsLink)
                {
                    outputZip.CreateEntry(ZipEntryName(item.TreeName, item.Path).TrimEnd('/') + "/");
                }
                else if (!item.IsTree)
                {
                    string blobReferenceName;
                    var model = browser.BrowseBlob(item.TreeName, item.Path, out blobReferenceName);
                    using (var entry = outputZip.CreateEntry(ZipEntryName(item.TreeName, item.Path)).Open())
                    {
                        entry.Write(model.Data, 0, model.Data.Length);
                    }
                }
                else
                {
                    // recursive call
                    AddTreeToZip(browser, item.TreeName, item.Path, outputZip);
                }
            }
        }

        [WebAuthorizeRepository]
        public ActionResult Tags(Guid id, string encodedName, int page = 1)
        {
            page = page >= 1 ? page : 1;

            ViewBag.ID = id;
            ViewBag.ShowShortMessageOnly = true;
            var repo = RepositoryRepository.GetRepository(id);
            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                var name = PathEncoder.Decode(encodedName);
                string referenceName;
                int totalCount;
                var commits = browser.GetTags(name, page, 10, out referenceName, out totalCount);
                PopulateBranchesData(browser, referenceName);
                ViewBag.TotalCount = totalCount;
                return View(new RepositoryCommitsModel
                {
                    Commits = commits,
                    Name = repo.Name,
                    Logo = new RepositoryLogoDetailModel(repo.Logo)
                });
            }
        }

        [WebAuthorizeRepository]
        public ActionResult Commits(Guid id, string encodedName, int? page = null)
        {
            page = page >= 1 ? page : 1;

            ViewBag.ID = id;
            ViewBag.ShowShortMessageOnly = true;
            var repo = RepositoryRepository.GetRepository(id);
            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                var name = PathEncoder.Decode(encodedName);
                string referenceName;
                int totalCount;
                var commits = browser.GetCommits(name, page.Value, 10, out referenceName, out totalCount);
                PopulateBranchesData(browser, referenceName);
                ViewBag.TotalCount = totalCount;

                var linksreg = repo.LinksUseGlobal ? UserConfiguration.Current.LinksRegex : repo.LinksRegex;
                var linksurl = repo.LinksUseGlobal ? UserConfiguration.Current.LinksUrl : repo.LinksUrl;
                foreach (var commit in commits)
                {
                    var links = new List<string>();
                    if (!string.IsNullOrEmpty(linksreg))
                    {
                        try
                        {
                            var matches = Regex.Matches(commit.Message, linksreg);
                            if (matches.Count > 0)
                            {
                                foreach (Match match in matches)
                                {
                                    IEnumerable<Group> groups = match.Groups.Cast<Group>();
                                    var link = "";
                                    try
                                    {
                                        var m = groups.Select(x => x.ToString()).ToArray();
                                        link = string.Format(linksurl, m);
                                    }
                                    catch (FormatException e)
                                    {
                                        link = "An error occured while trying to format the link. Exception: " + e.Message;
                                    }
                                    links.Add(link);
                                }
                            }
                        }
                        catch (ArgumentException e)
                        {
                            links.Add("An error occured while trying to match the regualar expression. Error: " + e.Message);
                        }
                    }
                    commit.Links = links;
                }
                PopulateCommitPipelines(id, commits.Select(c => c.ID));
                return View(new RepositoryCommitsModel
                {
                    Commits = commits,
                    Name = repo.Name,
                    Logo = new RepositoryLogoDetailModel(repo.Logo)
                });
            }
        }

        [WebAuthorizeRepository]
        public ActionResult Commit(Guid id, string commit)
        {
            ViewBag.ID = id;
            ViewBag.ShowShortMessageOnly = false;
            var repo = RepositoryRepository.GetRepository(id);
            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                var model = browser.GetCommitDetail(commit);
                if (model == null)
                {
                    return HttpNotFound();
                }
                PopulateCommitPipelines(id, new[] { model.ID });
                model.Name = repo.Name;
                model.Logo = new RepositoryLogoDetailModel(repo.Logo);
                return View(model);
            }
        }

        [WebAuthorize]
        [WebAuthorizeRepository]
        public ActionResult Clone(Guid id)
        {
            if (!CanCreateAnywhere())
            {
                return RedirectToAction("Unauthorized", "Home");
            }

            var model = ConvertRepositoryModel(RepositoryRepository.GetRepository(id), User);
            model.Name = "";
            // Offer the source's group if the user may create repositories there.
            model.AvailableGroups = CreatableGroups(CanCreateIn(model.GroupId) ? model.GroupId : null);
            var selected = model.AvailableGroups.FirstOrDefault(g => g.Selected) ?? model.AvailableGroups.FirstOrDefault();
            model.GroupId = selected == null || selected.Value == "" ? (Guid?)null : Guid.Parse(selected.Value);
            // model.Id is the source's, so don't reload it from the database: that would undo the above.
            PopulateCheckboxListData(ref model, reload: false);
            ViewBag.ID = id;
            return View(model);
        }

        [HttpPost]
        [WebAuthorize]
        [WebAuthorizeRepository]
        [ValidateAntiForgeryToken]
        public ActionResult Clone(Guid id, RepositoryDetailModel model)
        {
            if (model == null || !CanCreateIn(model.GroupId))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            model.AvailableGroups = CreatableGroups(model.GroupId);
            // The route id is the source repository, so the model's own name check looked in the
            // source's group.  Replace it with a check in the chosen group.
            if (ModelState.ContainsKey("Name"))
            {
                var nameErrors = ModelState["Name"].Errors;
                foreach (var duplicate in nameErrors.Where(e => e.ErrorMessage == Resources.Validation_Duplicate_Name).ToList())
                {
                    nameErrors.Remove(duplicate);
                }
            }
            if (!String.IsNullOrEmpty(model.Name) && !RepositoryRepository.NameIsUnique(Regex.Replace(model.Name, @"\s", ""), Guid.Empty, model.GroupId))
            {
                ModelState.AddModelError("Name", Resources.Validation_Duplicate_Name);
            }

            if (model != null && !String.IsNullOrEmpty(model.Name))
            {
                model.Name = Regex.Replace(model.Name, @"\s", "");
            }

            if (model != null && String.IsNullOrEmpty(model.Name))
            {
                ModelState.AddModelError("Name", Resources.Repository_Create_NameFailure);
            }
            else if (!PathResolver.IsUsable(PathResolver.GetFullPath(new RepositoryModel { Name = model.Name, GroupId = model.GroupId })))
            {
                // The folder would be longer than Windows allows.
                ModelState.AddModelError("Name", Resources.Path_TooLong);
            }
            else if (OldPathAllowed(model) && ModelState.IsValid)
            {
                var repo_model = ConvertRepositoryDetailModel(model);
                if (RepositoryRepository.Create(repo_model))
                {
                    string targetRepositoryPath = PathResolver.GetDirectory(repo_model);
                    if (!Directory.Exists(targetRepositoryPath))
                    {
                        var source_repo = RepositoryRepository.GetRepository(id);
                        string sourceRepositoryPath = PathResolver.GetDirectory(source_repo);

                        LibGit2Sharp.CloneOptions options = new LibGit2Sharp.CloneOptions()
                        {
                            IsBare = true,
                            Checkout = false
                        };

                        LibGit2Sharp.Repository.Clone(sourceRepositoryPath, targetRepositoryPath, options);

                        using (var repo = new LibGit2Sharp.Repository(targetRepositoryPath))
                        {
                            if (repo.Network.Remotes.Any(r => r.Name == "origin"))
                            {
                                repo.Network.Remotes.Remove("origin");
                            }
                        }

                        TempData["CloneSuccess"] = true;
                        return RedirectToAction("Index");
                    }
                    else
                    {
                        RepositoryRepository.Delete(repo_model.Id);
                        ModelState.AddModelError("", Resources.Repository_Create_DirectoryExists);
                    }
                }
                else
                {
                    ModelState.AddModelError("", Resources.Repository_Create_Failure);
                }
            }

            ViewBag.ID = id;
            PopulateCheckboxListData(ref model, reload: false);
            return View(model);
        }

        [WebAuthorizeRepository]
        public ActionResult History(Guid id, string encodedPath, string encodedName)
        {
            ViewBag.ID = id;
            ViewBag.ShowShortMessageOnly = true;
            var repo = RepositoryRepository.GetRepository(id);
            using (var browser = new RepositoryBrowser(PathResolver.GetDirectory(repo)))
            {
                var path = PathEncoder.Decode(encodedPath);
                var name = PathEncoder.Decode(encodedName);
                string referenceName;
                var commits = browser.GetHistory(path, name, out referenceName);
                return View(new RepositoryCommitsModel
                {
                    Commits = commits,
                    Name = repo.Name,
                    Logo = new RepositoryLogoDetailModel(repo.Logo)
                });
            }
        }

        private void PopulateCheckboxListData(ref RepositoryDetailModel model, bool reload = true)
        {
            model = reload && model.Id != Guid.Empty ? ConvertRepositoryModel(RepositoryRepository.GetRepository(model.Id), User) : model;
            model.AllAdministrators = MembershipService.GetAllUsers().ToArray();
            model.AllUsers = MembershipService.GetAllUsers().ToArray();
            model.AllTeams = TeamRepository.GetAllTeams().ToArray();
            if (model.PostedSelectedUsers != null && model.PostedSelectedUsers.Any())
            {
                model.Users = model.PostedSelectedUsers.Select(x => MembershipService.GetUserModel(x)).ToArray();
            }
            if (model.PostedSelectedTeams != null && model.PostedSelectedTeams.Any())
            {
                model.Teams = model.PostedSelectedTeams.Select(x => TeamRepository.GetTeam(x)).ToArray();
            }
            if (model.PostedSelectedAdministrators != null && model.PostedSelectedAdministrators.Any())
            {
                model.Administrators = model.PostedSelectedAdministrators.Select(x => MembershipService.GetUserModel(x)).ToArray();
            }
            model.PostedSelectedAdministrators = new Guid[0];
            model.PostedSelectedUsers = new Guid[0];
            model.PostedSelectedTeams = new Guid[0];
        }

        [HttpPost]
        [WebAuthorize(Roles = Definitions.Roles.Administrator)]
        // This takes an irrelevant ID, because there isn't a good route
        // to RepositoryController for anything without an Id which isn't the Index action
        public ActionResult Rescan(string id)
        {
            new RepositorySynchronizer().Run();
            return RedirectToAction("Index");
        }

        private void PopulateAddressBarData(string path)
        {
            ViewData["path"] = path;
        }

        private void PopulateBranchesData(RepositoryBrowser browser, string referenceName)
        {
            ViewData["referenceName"] = referenceName;
            ViewData["branches"] = browser.GetBranches();
            ViewData["tags"] = browser.GetTags();
            if (ViewBag.ID is Guid) PopulateRefPipelines((Guid)ViewBag.ID);
        }

        /// <summary>Pipeline status icons for branches and tags (the branch switcher, the front page): ViewData["ciRefs"].</summary>
        private IDictionary<string, Data.CiPipeline> PopulateRefPipelines(Guid id)
        {
            if (!Bonobo.Git.Server.Ci.CiSettings.Enabled || Ci == null) return null;
            var refs = Ci.LatestPipelinesForRefs(id);
            ViewData["ciRefs"] = refs;
            return refs;
        }

        /// <summary>Pipeline status icons for commits (the commit list and the commit page): ViewData["ciCommits"].</summary>
        private void PopulateCommitPipelines(Guid id, IEnumerable<string> shas)
        {
            if (!Bonobo.Git.Server.Ci.CiSettings.Enabled || Ci == null) return;
            ViewData["ciCommits"] = Ci.LatestPipelinesForCommits(id, shas.ToList());
        }

        private IEnumerable<RepositoryDetailModel> GetIndexModel()
        {
            var groupPaths = PathResolver.GetGroupPaths();
            return RepositoryPermissionService.GetAllPermittedRepositories(User.Id(), RepositoryAccessLevel.Pull).Select(x => ConvertRepositoryModel(x, User, groupPaths)).ToList();
        }

        public RepositoryDetailModel ConvertRepositoryModel(RepositoryModel model, IPrincipal User, IDictionary<Guid, string> groupPaths = null)
        {
            var fullPath = model == null ? null : PathResolver.GetFullPath(model, groupPaths);
            return model == null ? null : new RepositoryDetailModel
            {
                Id = model.Id,
                Name = model.Name,
                FullPath = fullPath,
                GroupId = model.GroupId,
                Group = model.Group,
                Description = model.Description,
                Users = model.Users,
                Administrators = model.Administrators,
                Teams = model.Teams,
                IsCurrentUserAdministrator = model.Administrators.Select(x => x.Id).Contains(User.Id()),
                AllowAnonymous = model.AnonymousAccess,
                AllowAnonymousPush = model.AllowAnonymousPush,
                Status = GetRepositoryStatus(fullPath),
                AuditPushUser = model.AuditPushUser,
                Logo = new RepositoryLogoDetailModel(model.Logo),
                LinksUseGlobal = model.LinksUseGlobal,
                LinksRegex = model.LinksRegex,
                LinksUrl = model.LinksUrl,
            };
        }

        private RepositoryDetailStatus GetRepositoryStatus(string fullPath)
        {
            string path;
            try
            {
                path = PathResolver.GetDirectoryForFullPath(fullPath);
            }
            catch (ArgumentException)
            {
                // An unusable path, e.g. a folder found on disk that is too long.
                return RepositoryDetailStatus.Unknown;
            }
            if (!Directory.Exists(path))
            {
                return RepositoryDetailStatus.Missing;
            }
            else
            {
                return RepositoryDetailStatus.Valid;
            }
        }

        private RepositoryModel ConvertRepositoryDetailModel(RepositoryDetailModel model)
        {
            return model == null ? null : new RepositoryModel
            {
                Id = model.Id,
                Name = model.Name,
                GroupId = model.GroupId,
                // With groups, the old free-text label can't be set from a form any more.
                Group = GroupRepository != null ? null : model.Group,
                Description = model.Description,
                Users = model.PostedSelectedUsers != null ? model.PostedSelectedUsers.Select(x => MembershipService.GetUserModel(x)).ToArray() : new UserModel[0],
                Administrators = model.PostedSelectedAdministrators != null ? model.PostedSelectedAdministrators.Select(x => MembershipService.GetUserModel(x)).ToArray() : new UserModel[0],
                Teams = model.PostedSelectedTeams != null ? model.PostedSelectedTeams.Select(x => TeamRepository.GetTeam(x)).ToArray() : new TeamModel[0],
                AnonymousAccess = model.AllowAnonymous,
                AuditPushUser = model.AuditPushUser,
                Logo = model.Logo != null ? model.Logo.BinaryData : null,
                AllowAnonymousPush = model.AllowAnonymousPush,
                RemoveLogo = model.Logo != null && model.Logo.RemoveLogo,
                LinksUseGlobal = model.LinksUseGlobal,
                LinksRegex = model.LinksRegex ?? "",
                LinksUrl = model.LinksUrl ?? ""
            };
        }

        private static void DeleteFileSystemInfo(FileSystemInfo fsi)
        {
            fsi.Attributes = FileAttributes.Normal;
            var di = fsi as DirectoryInfo;

            if (di != null)
            {
                foreach (var dirInfo in di.GetFileSystemInfos())
                {
                    DeleteFileSystemInfo(dirInfo);
                }
            }

            fsi.Delete();
        }
    }
}
