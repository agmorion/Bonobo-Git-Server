using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Mvc;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Helpers;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Controllers
{
    /// <summary>
    /// Group pages: the group tree, a group's contents and members, and creating, editing and
    /// deleting groups.  Groups a user can't see answer 404, so their names don't leak.
    /// </summary>
    public class GroupController : Controller
    {
        /// <summary>Null in Active Directory mode; every page then answers 404.</summary>
        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        [Dependency]
        public IRepositoryPermissionService PermissionService { get; set; }

        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        [Dependency]
        public IMembershipService MembershipService { get; set; }

        [Dependency]
        public ITeamRepository TeamRepository { get; set; }

        [Dependency]
        public IRepositoryPathResolver PathResolver { get; set; }

        [Dependency]
        public GroupTreeBuilder TreeBuilder { get; set; }

        [Dependency]
        public RepositoryMoveService Mover { get; set; }

        [Dependency]
        public BatchMoveService BatchMover { get; set; }

        protected override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            if (GroupRepository == null)
            {
                filterContext.Result = HttpNotFound();
                return;
            }
            base.OnActionExecuting(filterContext);
        }

        // ---- Viewing ----

        [WebAuthorize]
        public ActionResult Index()
        {
            var tree = TreeBuilder.Build(User.Id());
            return View(new GroupIndexModel
            {
                Groups = GroupTreeBuilder.TopLevel(tree),
                CanCreateTopLevelGroup = PermissionService.HasCreateTopLevelGroupPermission(User.Id()),
                Move = MovePage(null),
            });
        }

        [WebAuthorize]
        public ActionResult Detail(Guid id)
        {
            var tree = TreeBuilder.Build(User.Id());
            if (!tree.TryGetValue(id, out var node))
            {
                return HttpNotFound();
            }
            var role = node.Role;
            return View(new GroupDetailModel
            {
                Node = node,
                Breadcrumbs = GroupRepository.GetAncestry(id),
                Users = role.HasValue ? GroupRepository.GetUserRoles(id) : new List<GroupMemberModel>(),
                Teams = role.HasValue ? GroupRepository.GetTeamRoles(id) : new List<GroupMemberModel>(),
                CanManage = role >= GroupRole.Owner,
                CanCreateRepository = role >= GroupRole.Maintainer,
                IsEmpty = IsEmpty(id),
                Move = MovePage(id),
            });
        }

        // ---- Creating ----

        [WebAuthorize]
        public ActionResult Create(Guid? parentId)
        {
            if (!CanCreateIn(parentId))
            {
                return parentId.HasValue && !CanSee(parentId.Value) ? (ActionResult)HttpNotFound() : RedirectToAction("Unauthorized", "Home");
            }
            return View(NewEditModel(parentId));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult Create(GroupEditModel model)
        {
            if (!CanCreateIn(model.ParentId))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            model.Name = model.Name?.Trim();
            model.Path = model.Path?.Trim();
            ValidatePath(model);

            if (ModelState.IsValid)
            {
                var group = new RepositoryGroupModel
                {
                    Name = model.Name,
                    Path = model.Path,
                    Description = model.Description,
                    ParentId = model.ParentId,
                    Logo = ConvertIcon(model),
                };
                var result = GroupRepository.Create(group);
                if (result == GroupOperationResult.Success)
                {
                    if (!group.ParentId.HasValue)
                    {
                        // As in GitLab, the creator of a top-level group is its Owner.  Subgroups
                        // inherit their parent's members.
                        GroupRepository.SetUserRole(group.Id, User.Id(), GroupRole.Owner);
                    }
                    Log.Information("Group: {User} created group {Path}", User.Username(), GroupRepository.GetFullPath(group.Id));
                    TempData["GroupMessage"] = Resources.Group_Create_Success;
                    return RedirectToAction("Detail", new { id = group.Id });
                }
                ModelState.AddModelError("Path", ResultMessage(result));
            }
            var fresh = NewEditModel(model.ParentId);
            model.ParentPath = fresh.ParentPath;
            model.Breadcrumbs = fresh.Breadcrumbs;
            return View(model);
        }

        // ---- Editing ----

        [WebAuthorize]
        public ActionResult Edit(Guid id)
        {
            var group = GroupRepository.GetGroup(id);
            if (group == null || !CanSee(id))
            {
                return HttpNotFound();
            }
            if (!CanManage(id))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            var model = NewEditModel(group.ParentId);
            model.Id = group.Id;
            model.Name = group.Name;
            model.Path = group.Path;
            model.Description = group.Description;
            model.ExistingIcon = group.Logo;
            model.Breadcrumbs = GroupRepository.GetAncestry(id);
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult Edit(GroupEditModel model)
        {
            var group = GroupRepository.GetGroup(model.Id);
            if (group == null || !CanSee(model.Id))
            {
                return HttpNotFound();
            }
            if (!CanManage(model.Id))
            {
                return RedirectToAction("Unauthorized", "Home");
            }

            model.Name = model.Name?.Trim();
            model.Path = model.Path?.Trim();
            model.ParentId = group.ParentId;
            ValidatePath(model);

            if (ModelState.IsValid && model.Path != group.Path)
            {
                // A new path moves the group's folder and leaves redirects from the old git URLs.
                var renamed = Mover.RenameGroup(group.Id, model.Path);
                if (renamed != MoveResult.Success)
                {
                    ModelState.AddModelError("Path", RepositoryController.MoveMessage(renamed, Mover.BlockedOldPath));
                }
                group = GroupRepository.GetGroup(model.Id);
            }

            if (ModelState.IsValid)
            {
                group.Name = model.Name;
                group.Description = model.Description;
                group.Logo = ConvertIcon(model);
                group.RemoveLogo = model.RemoveIcon && group.Logo == null;
                var result = GroupRepository.Update(group);
                if (result == GroupOperationResult.Success)
                {
                    TempData["GroupMessage"] = Resources.Group_Edit_Success;
                    return RedirectToAction("Detail", new { id = group.Id });
                }
                ModelState.AddModelError("", ResultMessage(result));
            }
            var stored = GroupRepository.GetGroup(model.Id);
            var fresh = NewEditModel(stored.ParentId);
            model.ParentId = stored.ParentId;
            model.ParentPath = fresh.ParentPath;
            model.ExistingIcon = stored.Logo;
            model.Breadcrumbs = GroupRepository.GetAncestry(model.Id);
            return View(model);
        }

        // ---- Members ----

        [WebAuthorize]
        public ActionResult Members(Guid id)
        {
            if (!CanSee(id))
            {
                return HttpNotFound();
            }
            if (!CanManage(id))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            return View(MembersModel(id, TempData["GroupMessage"] as string, TempData["GroupError"] as bool? ?? false));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult Members(GroupMemberChange change)
        {
            if (change == null || !CanSee(change.Id))
            {
                return HttpNotFound();
            }
            if (!CanManage(change.Id))
            {
                return RedirectToAction("Unauthorized", "Home");
            }

            bool isTeam = string.Equals(change.Kind, "team", StringComparison.OrdinalIgnoreCase);
            string error = CheckOwnersRemain(change.Id, isTeam, change.MemberId, change.Role);
            if (error == null)
            {
                var done = isTeam
                    ? GroupRepository.SetTeamRole(change.Id, change.MemberId, change.Role)
                    : GroupRepository.SetUserRole(change.Id, change.MemberId, change.Role);
                error = done ? null : Resources.Group_Members_NotFound;
                if (done)
                {
                    Log.Information("Group: {User} set {Kind} {Member} to {Role} on group {Group}", User.Username(), isTeam ? "team" : "user", change.MemberId, (object)change.Role ?? "none", change.Id);
                }
            }
            TempData["GroupMessage"] = error ?? Resources.Group_Members_Saved;
            TempData["GroupError"] = error != null;
            return RedirectToAction("Members", new { id = change.Id });
        }

        // ---- Moving ----

        [WebAuthorize]
        public ActionResult Move(Guid id)
        {
            var group = GroupRepository.GetGroup(id);
            if (group == null || !CanSee(id))
            {
                return HttpNotFound();
            }
            if (!CanManage(id))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            return View(MoveModel(group, null, null));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult Move(Guid id, Guid? destinationParentId)
        {
            var group = GroupRepository.GetGroup(id);
            if (group == null || !CanSee(id))
            {
                return HttpNotFound();
            }
            // Owner of the group, and Owner of the new parent (or allowed to create top-level groups).
            if (!CanManage(id) || !CanCreateIn(destinationParentId))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            var result = Mover.MoveGroup(id, destinationParentId);
            if (result == MoveResult.Success)
            {
                if (!destinationParentId.HasValue && !GroupRepository.GetUserRoles(id).Any(m => m.Role == GroupRole.Owner) &&
                    !GroupRepository.GetTeamRoles(id).Any(m => m.Role == GroupRole.Owner))
                {
                    // A new top-level group keeps the mover as Owner, so it isn't left without one.
                    GroupRepository.SetUserRole(id, User.Id(), GroupRole.Owner);
                }
                TempData["GroupMessage"] = Resources.Group_Move_Success;
                return RedirectToAction("Detail", new { id });
            }
            return View(MoveModel(group, destinationParentId, RepositoryController.MoveMessage(result, Mover.BlockedOldPath)));
        }

        private GroupMoveModel MoveModel(RepositoryGroupModel group, Guid? selected, string error)
        {
            var all = GroupRepository.GetAllGroups();
            // Not into itself or below itself, and not where it already is.
            var excluded = new HashSet<Guid> { group.Id };
            for (bool added = true; added;)
            {
                added = false;
                foreach (var g in all.Where(g => g.ParentId.HasValue && excluded.Contains(g.ParentId.Value) && !excluded.Contains(g.Id)))
                {
                    excluded.Add(g.Id);
                    added = true;
                }
            }

            var destinations = new List<SelectListItem>();
            if (group.ParentId.HasValue && PermissionService.HasCreateTopLevelGroupPermission(User.Id()))
            {
                destinations.Add(new SelectListItem { Value = "", Text = Resources.Group_Move_TopLevel, Selected = selected == null });
            }
            var roles = PermissionService.GetGroupRoles(User.Id());
            destinations.AddRange(all
                .Where(g => !excluded.Contains(g.Id) && g.Id != group.ParentId && roles.ContainsKey(g.Id) && roles[g.Id] >= GroupRole.Owner)
                .Select(g => new SelectListItem { Value = g.Id.ToString(), Text = GroupRepository.GetFullPath(g.Id), Selected = g.Id == selected })
                .OrderBy(i => i.Text, StringComparer.CurrentCultureIgnoreCase));

            return new GroupMoveModel
            {
                Id = group.Id,
                Name = group.Name,
                FullPath = GroupRepository.GetFullPath(group.Id),
                Breadcrumbs = GroupRepository.GetAncestry(group.Id),
                Destinations = destinations,
                Error = error,
            };
        }

        // ---- Moving several items (drag and drop, "Move selected") ----

        /// <summary>Checks a batch move without changing anything; the page shows the result for confirmation.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult MoveCheck(Guid[] repositories, Guid[] groups, Guid? destinationId)
        {
            var plan = BatchMover.Check(User.Id(), Selection(repositories, groups), destinationId);
            return Json(PlanJson(plan));
        }

        /// <summary>Checks the batch again and, if every check passes, moves the items.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult MoveSelected(Guid[] repositories, Guid[] groups, Guid? destinationId)
        {
            var result = BatchMover.Move(User.Id(), Selection(repositories, groups), destinationId);
            Log.Information("Batch move by {User}: {Moved} moved, {NotMoved} not moved", User.Username(), result.Moved.Count, result.NotMoved.Count);
            if (result.Checked && result.NotMoved.Count == 0)
            {
                TempData["GroupMessage"] = result.Moved.Count == 1 ? Resources.BatchMove_DoneOne : string.Format(Resources.BatchMove_DoneAll, result.Moved.Count);
            }
            return Json(new
            {
                isChecked = result.Checked,
                plan = PlanJson(result.Plan),
                moved = result.Moved.Select(EntryJson),
                notMoved = result.NotMoved.Select(EntryJson),
            });
        }

        /// <summary>
        /// Where the user may move things: the top level and every group with Maintainer or more,
        /// each saying whether it takes repositories (Maintainer) and groups (Owner).
        /// </summary>
        [WebAuthorize]
        public ActionResult MoveDestinations()
        {
            var userId = User.Id();
            var roles = PermissionService.GetGroupRoles(userId);
            var destinations = new List<object>
            {
                new
                {
                    id = "",
                    path = "",
                    name = Resources.Group_Move_TopLevel,
                    repositories = BatchMover.CanReceiveRepositories(userId, null),
                    groups = BatchMover.CanReceiveGroups(userId, null),
                },
            };
            destinations.AddRange(GroupRepository.GetAllGroups()
                .Where(g => roles.TryGetValue(g.Id, out var role) && role >= GroupRole.Maintainer)
                .Select(g => new { g.Id, Path = GroupRepository.GetFullPath(g.Id), Role = roles[g.Id] })
                .OrderBy(g => g.Path, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => new
                {
                    id = g.Id.ToString(),
                    path = g.Path,
                    name = g.Path,
                    repositories = g.Role >= GroupRole.Maintainer,
                    groups = g.Role >= GroupRole.Owner,
                }));
            return Json(new { destinations }, JsonRequestBehavior.AllowGet);
        }

        private GroupMovePageModel MovePage(Guid? pageGroupId)
        {
            var userId = User.Id();
            return new GroupMovePageModel
            {
                Enabled = PermissionService.GetGroupRoles(userId).Values.Any(r => r >= GroupRole.Owner),
                PageGroupId = pageGroupId,
                TopLevelTakesRepositories = BatchMover.CanReceiveRepositories(userId, null),
                TopLevelTakesGroups = BatchMover.CanReceiveGroups(userId, null),
            };
        }

        private static IEnumerable<MoveItem> Selection(Guid[] repositories, Guid[] groups)
        {
            return (repositories ?? new Guid[0]).Select(id => new MoveItem { Kind = MoveItemKind.Repository, Id = id })
                .Concat((groups ?? new Guid[0]).Select(id => new MoveItem { Kind = MoveItemKind.Group, Id = id }));
        }

        private object PlanJson(BatchMovePlan plan)
        {
            return new
            {
                canMove = plan.CanMove,
                destinationId = plan.DestinationId.HasValue ? plan.DestinationId.Value.ToString() : "",
                destination = plan.DestinationId.HasValue ? plan.DestinationPath : Resources.Group_Move_TopLevel,
                items = plan.Items.Select(EntryJson),
                movingWithTheirGroup = plan.MovingWithTheirGroup.Select(EntryJson),
                alreadyThere = plan.AlreadyThere.Select(EntryJson),
                problems = plan.Problems,
            };
        }

        private object EntryJson(BatchMoveEntry entry)
        {
            var isGroup = entry.Kind == MoveItemKind.Group;
            var known = entry.OldPath != "?";
            return new
            {
                kind = isGroup ? "group" : "repository",
                id = entry.Id.ToString(),
                name = entry.Name,
                oldUrl = known ? GitUrl(entry.OldPath, isGroup) : "",
                newUrl = known ? GitUrl(entry.NewPath, isGroup) : "",
                repositoriesInside = entry.RepositoriesInside,
                problem = entry.Problem,
            };
        }

        /// <summary>A repository's git URL, or for a group the start of the git URLs inside it.</summary>
        private string GitUrl(string fullPath, bool isGroup)
        {
            var server = System.Configuration.ConfigurationManager.AppSettings["GitServerPath"]
                ?? string.Format("{0}://{1}{2}{3}/", Request.Url.Scheme, Request.Url.Host,
                    Request.Url.IsDefaultPort ? "" : ":" + Request.Url.Port,
                    Request.ApplicationPath == "/" ? "" : Request.ApplicationPath);
            return server + fullPath + (isGroup ? "/" : ".git");
        }

        // ---- Deleting ----

        [WebAuthorize]
        public ActionResult Delete(Guid id)
        {
            var tree = TreeBuilder.Build(User.Id());
            if (!tree.TryGetValue(id, out var node))
            {
                return HttpNotFound();
            }
            if (!CanManage(id))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            return View(new GroupDetailModel
            {
                Node = node,
                Breadcrumbs = GroupRepository.GetAncestry(id),
                CanManage = true,
                IsEmpty = IsEmpty(id),
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [ActionName("Delete")]
        [WebAuthorize]
        public ActionResult DeleteConfirmed(Guid id)
        {
            var group = GroupRepository.GetGroup(id);
            if (group == null || !CanSee(id))
            {
                return HttpNotFound();
            }
            if (!CanManage(id))
            {
                return RedirectToAction("Unauthorized", "Home");
            }

            var folder = GroupFolder(id);
            var result = GroupRepository.Delete(id);
            if (result != GroupOperationResult.Success)
            {
                TempData["GroupMessage"] = ResultMessage(result);
                return RedirectToAction("Detail", new { id });
            }
            Log.Information("Group: {User} deleted group {Id} ({Folder})", User.Username(), id, folder);
            RemoveEmptyFolder(folder);
            TempData["GroupMessage"] = Resources.Group_Delete_Success;
            return group.ParentId.HasValue ? RedirectToAction("Detail", new { id = group.ParentId.Value }) : RedirectToAction("Index");
        }

        // ---- Helpers ----

        private bool CanSee(Guid id)
        {
            return TreeBuilder.Build(User.Id()).ContainsKey(id);
        }

        private bool CanManage(Guid id)
        {
            return PermissionService.HasGroupPermission(User.Id(), id, GroupRole.Owner);
        }

        private bool CanCreateIn(Guid? parentId)
        {
            return parentId.HasValue
                ? GroupRepository.GetGroup(parentId.Value) != null && CanManage(parentId.Value)
                : PermissionService.HasCreateTopLevelGroupPermission(User.Id());
        }

        private bool IsEmpty(Guid id)
        {
            return !GroupRepository.GetChildGroups(id).Any() && !RepositoryRepository.GetAllRepositories().Any(r => r.GroupId == id);
        }

        private GroupEditModel NewEditModel(Guid? parentId)
        {
            return new GroupEditModel
            {
                ParentId = parentId,
                ParentPath = parentId.HasValue ? GroupRepository.GetFullPath(parentId.Value) : "",
                Breadcrumbs = parentId.HasValue ? GroupRepository.GetAncestry(parentId.Value) : new List<RepositoryGroupModel>(),
            };
        }

        private void ValidatePath(GroupEditModel model)
        {
            if (string.IsNullOrEmpty(model.Path))
            {
                return;
            }
            if (!RepositoryGroupRules.IsValidPath(model.Path))
            {
                ModelState.AddModelError("Path", Resources.Group_Path_Invalid);
                return;
            }
            var parentPath = model.ParentId.HasValue ? GroupRepository.GetFullPath(model.ParentId.Value) : null;
            if (!PathResolver.IsUsable(parentPath == null ? model.Path : parentPath + "/" + model.Path))
            {
                ModelState.AddModelError("Path", Resources.Path_TooLong);
            }
        }

        /// <summary>The uploaded icon as PNG, or null if none was uploaded.  ValidLogo has already checked it.</summary>
        private static byte[] ConvertIcon(GroupEditModel model)
        {
            if (model.Icon == null || model.Icon.ContentLength == 0)
            {
                return null;
            }
            return LogoImage.Convert(model.Icon.InputStream, out var png) == LogoImage.Check.Ok ? png : null;
        }

        private static string ResultMessage(GroupOperationResult result)
        {
            switch (result)
            {
                case GroupOperationResult.InvalidPath: return Resources.Group_Path_Invalid;
                case GroupOperationResult.PathInUse: return Resources.Group_Path_InUse;
                case GroupOperationResult.TooDeep: return Resources.Group_TooDeep;
                case GroupOperationResult.NotEmpty: return Resources.Group_Delete_NotEmpty;
                case GroupOperationResult.ParentNotFound:
                case GroupOperationResult.NotFound: return Resources.Group_NotFound;
                default: return result.ToString();
            }
        }

        private GroupMembersModel MembersModel(Guid id, string message, bool isError)
        {
            var group = GroupRepository.GetGroup(id);
            var users = GroupRepository.GetUserRoles(id).OrderBy(m => m.Name).ToList();
            var teams = GroupRepository.GetTeamRoles(id).OrderBy(m => m.Name).ToList();

            var inherited = new List<InheritedGroupMember>();
            foreach (var ancestor in GroupRepository.GetAncestry(id).Where(g => g.Id != id))
            {
                inherited.AddRange(GroupRepository.GetUserRoles(ancestor.Id).Select(m => new InheritedGroupMember { Name = m.Name, Role = m.Role, From = ancestor }));
                inherited.AddRange(GroupRepository.GetTeamRoles(ancestor.Id).Select(m => new InheritedGroupMember { Name = m.Name, Role = m.Role, From = ancestor, IsTeam = true }));
            }

            return new GroupMembersModel
            {
                Group = group,
                FullPath = GroupRepository.GetFullPath(id),
                Breadcrumbs = GroupRepository.GetAncestry(id),
                Users = users,
                Teams = teams,
                Inherited = inherited,
                OtherUsers = MembershipService.GetAllUsers()
                    .Where(u => users.All(m => m.MemberId != u.Id))
                    .OrderBy(u => u.DisplayName)
                    .Select(u => new SelectListItem { Value = u.Id.ToString(), Text = u.DisplayName + " (" + u.Username + ")" })
                    .ToList(),
                OtherTeams = TeamRepository.GetAllTeams()
                    .Where(t => teams.All(m => m.MemberId != t.Id))
                    .OrderBy(t => t.Name)
                    .Select(t => new SelectListItem { Value = t.Id.ToString(), Text = t.Name })
                    .ToList(),
                Message = message,
                IsError = isError,
            };
        }

        /// <summary>
        /// A top-level group must keep at least one direct Owner, as in GitLab, so that someone
        /// other than a system administrator can manage it.  Returns an error message, or null.
        /// </summary>
        private string CheckOwnersRemain(Guid groupId, bool isTeam, Guid memberId, GroupRole? newRole)
        {
            var group = GroupRepository.GetGroup(groupId);
            if (group == null || group.ParentId.HasValue || newRole == GroupRole.Owner)
            {
                return null;
            }
            var owners = GroupRepository.GetUserRoles(groupId).Where(m => m.Role == GroupRole.Owner).Select(m => Tuple.Create(false, m.MemberId))
                .Concat(GroupRepository.GetTeamRoles(groupId).Where(m => m.Role == GroupRole.Owner).Select(m => Tuple.Create(true, m.MemberId)))
                .ToList();
            var remaining = owners.Where(o => !(o.Item1 == isTeam && o.Item2 == memberId)).ToList();
            return owners.Count > 0 && remaining.Count == 0 ? Resources.Group_Members_LastOwner : null;
        }

        private string GroupFolder(Guid id)
        {
            var path = GroupRepository.GetFullPath(id);
            if (path == null) return null;
            try
            {
                return PathResolver.GetDirectoryForFullPath(path);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        /// <summary>Removes a deleted group's folder if nothing is left in it.</summary>
        private static void RemoveEmptyFolder(string folder)
        {
            try
            {
                if (folder != null && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                }
            }
            catch (IOException ex)
            {
                Log.Warning(ex, "Group: couldn't remove folder {Folder}", folder);
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Warning(ex, "Group: couldn't remove folder {Folder}", folder);
            }
        }
    }
}
