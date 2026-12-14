using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Web;
using System.Web.Mvc;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Ci;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Security;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Controllers
{
    /// <summary>
    /// CI variables (repository administrators; group Owners), the CI variable key (system
    /// administrators) and artifacts on the pages (anyone who may pull).  See docs/design/runners.md.
    /// </summary>
    public partial class CiController
    {
        [Dependency]
        public IMembershipService MembershipService { get; set; }

        // ---- CI variables ----

        /// <summary>The variables page of a repository or group, or null if the user may not manage it.</summary>
        private CiVariablesModel VariablesPage(Guid? repositoryId, Guid? groupId)
        {
            var model = new CiVariablesModel { RepositoryId = repositoryId, GroupId = groupId };
            List<Guid> parents;
            if (repositoryId.HasValue)
            {
                var repository = RepositoryRepository.FindRepository(repositoryId.Value);
                if (repository == null || !MayManageRepositoryRunners(repository.Id)) return null;
                model.Name = PathResolver.GetFullPath(repository);
                parents = GroupChain(repository.GroupId);
            }
            else if (groupId.HasValue)
            {
                var group = GroupRepository?.GetGroup(groupId.Value);
                if (group == null || !MayManageGroupRunners(group.Id)) return null;
                model.Name = GroupRepository.GetFullPath(group.Id);
                parents = GroupRepository.GetAncestry(group.Id).Select(g => g.Id).Where(id => id != group.Id).ToList();
            }
            else
            {
                return null;
            }
            model.Variables = Ci.Variables(repositoryId, repositoryId.HasValue ? null : groupId).Select(Row).ToList();
            foreach (var parent in parents)
            {
                var path = GroupRepository.GetFullPath(parent);
                model.Inherited.AddRange(Ci.Variables(null, parent).Select(v => { var row = Row(v); row.From = path; row.Value = null; return row; }));
            }
            return model;
        }

        private static CiVariableRow Row(CiVariable v)
        {
            var row = new CiVariableRow { Id = v.Id, Key = v.Key, Masked = v.Masked, File = v.VariableType == CiVariableType.File };
            try
            {
                row.Value = CiSecrets.Decrypt(v.Value);
            }
            catch (CiSecrets.UnreadableException)
            {
                row.Unreadable = true;
            }
            return row;
        }

        // Ci/Variables?repositoryId=... or ?groupId=...
        [WebAuthorize]
        public ActionResult Variables(Guid? repositoryId = null, Guid? groupId = null)
        {
            var model = VariablesPage(repositoryId, groupId);
            return model == null ? NotAllowed() : View(model);
        }

        [HttpPost, ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult SaveVariable(Guid? repositoryId, Guid? groupId, long? id, string key, string value, bool masked = false, bool file = false, bool keep = false)
        {
            var model = VariablesPage(repositoryId, groupId);
            if (model == null) return NotAllowed();
            // Masked and unreadable values aren't shown again, so for those (keep) an empty value field keeps
            // the stored value.  Otherwise the field held the value, and emptying it means an empty value.
            keep = keep && id.HasValue && string.IsNullOrEmpty(value);
            var error = Ci.SaveVariable(repositoryId, repositoryId.HasValue ? null : groupId, id, key, keep ? null : (value ?? "").Replace("\r\n", "\n"),
                masked, file ? CiVariableType.File : CiVariableType.EnvVar);
            if (error != null)
            {
                model.Error = error;
                model.Form = new CiVariableRow { Id = id, Key = key, Masked = masked, File = file, Keep = keep };
                return View("Variables", model);
            }
            Log.Information("CI: {User} saved the CI variable {Key} of {Scope}", User.Username(), key, model.Name);
            TempData["CiVariableSaved"] = key;
            return RedirectToAction("Variables", new { repositoryId, groupId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult DeleteVariable(long id, Guid? repositoryId, Guid? groupId)
        {
            var model = VariablesPage(repositoryId, groupId);
            if (model == null) return NotAllowed();
            if (model.Variables.Any(v => v.Id == id))
            {
                Ci.DeleteVariable(id);
                Log.Information("CI: {User} deleted CI variable {Id} of {Scope}", User.Username(), id, model.Name);
            }
            return RedirectToAction("Variables", new { repositoryId, groupId });
        }

        // ---- the CI variable key (system administrators) ----

        private CiKeyModel KeyPage()
        {
            var values = Ci.AllVariableValues();
            return new CiKeyModel
            {
                HasKey = CiSecrets.HasKey,
                Variables = values.Count,
                Unreadable = values.Count(v => !CiSecrets.CanDecrypt(v)),
            };
        }

        private bool PasswordConfirmed(string password)
        {
            return !string.IsNullOrEmpty(password) && MembershipService.ValidateUser(User.Username(), password) == ValidationResult.Success;
        }

        // Ci/Key
        [WebAuthorize(Roles = Definitions.Roles.Administrator)]
        public ActionResult Key()
        {
            return View(KeyPage());
        }

        [HttpPost, ValidateAntiForgeryToken]
        [WebAuthorize(Roles = Definitions.Roles.Administrator)]
        public ActionResult ExportKey(string password)
        {
            if (!PasswordConfirmed(password))
            {
                var model = KeyPage();
                model.Error = Resources.Ci_Key_WrongPassword;
                return View("Key", model);
            }
            string text;
            try
            {
                text = CiSecrets.ExportText();
            }
            catch (CiSecrets.UnreadableException ex)
            {
                var model = KeyPage();
                model.Error = string.Format(Resources.Ci_Key_ExportUnreadable, ex.Message);
                return View("Key", model);
            }
            Log.Warning("CI: {User} exported the CI variable key", User.Username());
            var file = Encoding.ASCII.GetBytes(text);
            return File(file, "application/octet-stream", "bonobo-ci-variables.key");
        }

        [HttpPost, ValidateAntiForgeryToken]
        [WebAuthorize(Roles = Definitions.Roles.Administrator)]
        public ActionResult ImportKey(string password, HttpPostedFileBase keyFile)
        {
            var model = KeyPage();
            if (!PasswordConfirmed(password))
            {
                model.Error = Resources.Ci_Key_WrongPassword;
                return View("Key", model);
            }
            byte[] key = null;
            if (keyFile != null && keyFile.ContentLength > 0 && keyFile.ContentLength < 10000)
            {
                using (var reader = new StreamReader(keyFile.InputStream, Encoding.ASCII))
                {
                    key = CiSecrets.ParseExport(reader.ReadToEnd());
                }
            }
            if (key == null)
            {
                model.Error = Resources.Ci_Key_NotAKey;
                return View("Key", model);
            }
            var unreadable = CiSecrets.Import(key, Ci.AllVariableValues());
            if (unreadable > 0)
            {
                model.Error = string.Format(Resources.Ci_Key_Mismatch, unreadable);
                return View("Key", model);
            }
            Log.Warning("CI: {User} imported a CI variable key", User.Username());
            model = KeyPage();
            model.Imported = true;
            return View("Key", model);
        }

        // ---- the CI file help page ----

        private static string _helpHtml;

        // Ci/Help: what a CI file may contain (Content/Help/ci-file.md), for everyone.
        public ActionResult Help()
        {
            if (_helpHtml == null)
            {
                var markdown = System.IO.File.ReadAllText(Server.MapPath("~/Content/Help/ci-file.md"), Encoding.UTF8);
                _helpHtml = Bonobo.Git.Server.Helpers.MarkdownRenderer.Render(markdown, "", null);
            }
            return View((object)_helpHtml);
        }

        // ---- artifacts on the pages ----

        // Ci/Artifacts/7 (the archive), Ci/Artifacts/7?path=dir/file (one file in it)
        public ActionResult Artifacts(long id, string path = null)
        {
            var job = Ci.Job(id);
            var pipeline = job == null ? null : Ci.Pipeline(job.PipelineId);
            var repository = pipeline == null ? null : Visible(pipeline.RepositoryId);
            if (repository == null) return NotVisible();
            var artifact = Ci.Artifact(id);
            var file = CiFiles.ArtifactPath(id);
            if (artifact == null || !System.IO.File.Exists(file)) return HttpNotFound();
            // Anyone who can push decides what is in an archive: always a download, never a page of this site.
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            if (string.IsNullOrEmpty(path))
            {
                return File(file, "application/zip", artifact.FileName);
            }
            // One file out of the archive, copied to memory first so the archive is closed before the answer is sent.
            using (var zip = ZipFile.OpenRead(file))
            {
                var entry = zip.GetEntry(path);
                if (entry == null || entry.FullName.EndsWith("/")) return HttpNotFound();
                if (entry.Length > 200L * 1024 * 1024) return new HttpStatusCodeResult(HttpStatusCode.RequestEntityTooLarge);
                using (var stream = entry.Open())
                using (var copy = new MemoryStream())
                {
                    stream.CopyTo(copy);
                    return File(copy.ToArray(), MimeMapping.GetMimeMapping(entry.Name), entry.Name);
                }
            }
        }

        /// <summary>The job page's artifacts block: the archive, whether it is kept, and its files (at most 1000).</summary>
        private CiJobArtifacts JobArtifacts(CiJob job)
        {
            var artifact = Ci.Artifact(job.Id);
            var file = CiFiles.ArtifactPath(job.Id);
            if (artifact == null || !System.IO.File.Exists(file)) return null;
            var result = new CiJobArtifacts { Artifact = artifact, Kept = artifact.ExpiresAt.HasValue && Ci.KeepsArtifacts(job.PipelineId) };
            try
            {
                using (var zip = ZipFile.OpenRead(file))
                {
                    var files = zip.Entries.Where(e => !e.FullName.EndsWith("/")).ToList();
                    result.FileCount = files.Count;
                    result.Files = files.Take(1000).Select(e => new CiArtifactFile { Path = e.FullName, Size = e.Length }).ToList();
                }
            }
            catch (InvalidDataException ex)
            {
                Log.Warning(ex, "CI: the artifacts of job {JobId} aren't a readable zip", job.Id);
                result.Files = new List<CiArtifactFile>();
            }
            return result;
        }
    }

    public class CiVariableRow
    {
        public long? Id { get; set; }
        public string Key { get; set; }
        /// <summary>Decrypted; null for inherited variables (not shown) and unreadable ones.</summary>
        public string Value { get; set; }
        public bool Masked { get; set; }
        public bool File { get; set; }
        public bool Unreadable { get; set; }
        /// <summary>For the form: the value isn't shown, and an empty value field keeps it.</summary>
        public bool Keep { get; set; }
        /// <summary>For inherited variables: the group they are set on.</summary>
        public string From { get; set; }
    }

    public class CiVariablesModel
    {
        public Guid? RepositoryId { get; set; }
        public Guid? GroupId { get; set; }
        public string Name { get; set; }
        public List<CiVariableRow> Variables { get; set; } = new List<CiVariableRow>();
        /// <summary>Variables of the groups above, which jobs here get too (a name set here wins).</summary>
        public List<CiVariableRow> Inherited { get; } = new List<CiVariableRow>();
        public string Error { get; set; }
        /// <summary>The form's values after an error.</summary>
        public CiVariableRow Form { get; set; }
    }

    public class CiKeyModel
    {
        public bool HasKey { get; set; }
        public int Variables { get; set; }
        public int Unreadable { get; set; }
        public string Error { get; set; }
        public bool Imported { get; set; }
    }

    public class CiArtifactFile
    {
        public string Path { get; set; }
        public long Size { get; set; }
    }

    public class CiJobArtifacts
    {
        public CiArtifact Artifact { get; set; }
        /// <summary>Past its expiry, but kept: the newest successful pipeline of its branch.</summary>
        public bool Kept { get; set; }
        public int FileCount { get; set; }
        public List<CiArtifactFile> Files { get; set; }
    }
}
