using System;
using System.Linq;
using Bonobo.Git.Server.App_GlobalResources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    using TC = TestCategories;

    /// <summary>User pictures (docs/design/avatars.md).</summary>
    [TestClass]
    public class AvatarTests : EdgeTestBase
    {
        /// <summary>
        /// Puts a picture into the profile's file input, as choosing a file does: a PNG drawn in the page
        /// (<paramref name="width"/> x <paramref name="height"/>), or with <paramref name="text"/> a file
        /// that only claims to be a PNG.
        /// </summary>
        private static void ChoosePicture(int width = 300, int height = 200, string text = null)
        {
            Browser.Run(@"
                var bytes;
                if (" + EdgeBrowser.Js(text) + @" !== null) {
                    bytes = new TextEncoder().encode(" + EdgeBrowser.Js(text) + @");
                } else {
                    var c = document.createElement('canvas'); c.width = " + width + "; c.height = " + height + @";
                    var g = c.getContext('2d'); g.fillStyle = '#3a7'; g.fillRect(0, 0, c.width, c.height);
                    var b64 = c.toDataURL('image/png').split(',')[1], s = atob(b64);
                    bytes = new Uint8Array(s.length); for (var i = 0; i < s.length; i++) bytes[i] = s.charCodeAt(i);
                }
                var dt = new DataTransfer(); dt.items.add(new File([bytes], 'me.png', { type: 'image/png' }));
                document.getElementById('picture-file').files = dt.files;");
        }

        private static void Upload()
        {
            Submit("Account/UploadAvatar");
        }

        private static string TopBarPicture()
        {
            return Browser.Eval<string>("(e => e.tagName === 'IMG' ? 'img:' + e.getAttribute('src') : 'initials:' + e.textContent)(document.querySelector('.account-picture'))");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void UsersUploadAndRemoveTheirPicture()
        {
            var name = Unique("pic");
            var id = CreateUser(name);
            SignIn(name, UserPassword);
            Go("Repository/Index");
            Assert.AreEqual("initials:" + Bonobo.Git.Server.Helpers.AvatarHtml.Initials("Given " + name), TopBarPicture(), "initials of Given " + name);

            Browser.Navigate(Browser.Property<string>("#menu-profile", "href"));
            Assert.IsFalse(Browser.Exists("#remove-picture"), "nothing to remove yet");
            ChoosePicture();
            Upload();
            Assert.AreEqual(Resources.Avatar_Saved, Browser.Text("#picture-saved"));
            StringAssert.StartsWith(TopBarPicture(), "img:");
            StringAssert.Contains(TopBarPicture(), "/Account/Avatar/" + id + "?v=");
            Browser.WaitFor("document.querySelector('.user-avatar.large').complete");
            Assert.AreEqual(192, Browser.Eval<int>("document.querySelector('.user-avatar.large').naturalWidth"), "scaled down to fit 192 pixels");
            Assert.AreEqual(128, Browser.Eval<int>("document.querySelector('.user-avatar.large').naturalHeight"));

            // Anyone may load it: commits of public repositories show it to anonymous visitors too.
            var src = TopBarPicture().Substring(4);
            SignOut();
            Assert.AreEqual("200 image/png", Browser.Eval<string>("fetch(" + EdgeBrowser.Js(src) + ").then(r => r.status + ' ' + r.headers.get('content-type'))"));
            Assert.AreEqual(404, Browser.Eval<int>("fetch(" + EdgeBrowser.Js(Site + "/Account/Avatar/" + Guid.NewGuid()) + ").then(r => r.status)"));

            SignIn(name, UserPassword);
            Go("Account/Edit/" + id);
            Browser.AndWaitForPage(() => Browser.Click("#remove-picture"));
            Assert.AreEqual(Resources.Avatar_Removed, Browser.Text("#picture-saved"));
            StringAssert.StartsWith(TopBarPicture(), "initials:");
            Assert.IsFalse(Browser.Exists("#remove-picture"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void FilesThatArentPicturesAreRefused()
        {
            var name = Unique("bad");
            var id = CreateUser(name);
            SignIn(name, UserPassword);
            Go("Account/Edit/" + id);
            ChoosePicture(text: "not a picture");
            Upload();
            Assert.AreEqual(Resources.Logo_NotASupportedImage, Browser.Text("#picture-error"));
            StringAssert.StartsWith(TopBarPicture(), "initials:");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OnlyTheUserAndSystemAdministratorsChangeAPicture()
        {
            var owner = Unique("own");
            var ownerId = CreateUser(owner);
            var other = Unique("oth");
            var otherId = CreateUser(other);

            // A system administrator can set and take down anyone's picture.
            Go("Account/Edit/" + ownerId);
            ChoosePicture();
            Upload();
            Assert.IsTrue(Browser.Exists("#remove-picture"));

            // Another user can't, even with a valid form token of their own.
            SignIn(other, UserPassword);
            Go("Account/Edit/" + otherId);
            var status = Browser.Eval<string>(@"(() => {
                var f = new FormData(); f.append('__RequestVerificationToken', document.querySelector('form[action*=RemoveAvatar], form[action*=UploadAvatar]').elements.__RequestVerificationToken.value);
                return fetch('" + Site + "/Account/RemoveAvatar/" + ownerId + @"', { method: 'POST', body: f }).then(r => r.url);
            })()");
            StringAssert.Contains(status, "Home/Unauthorized");

            SignInAsAdmin();
            Go("Account/Edit/" + ownerId);
            Assert.IsTrue(Browser.Exists("#remove-picture"), "still there");
            Browser.AndWaitForPage(() => Browser.Click("#remove-picture"));
            Assert.IsFalse(Browser.Exists("#remove-picture"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void PicturesShowInListsAndNextToCommitAuthors()
        {
            var name = Unique("au");
            var id = CreateUser(name);
            Go("Account/Edit/" + id);
            ChoosePicture();
            Upload();
            var picture = "/Account/Avatar/" + id + "?v=";

            Go("Account/Index");
            StringAssert.Contains(Browser.Eval<string>("Array.from(document.querySelectorAll('img.user-avatar')).map(i => i.getAttribute('src')).join(' ')"), picture, "the users list");

            var repo = Unique("pics");
            CreateRepository(repo);
            // On the repository page the Owners (the admin and the user) have pictures: a little room
            // between a picture and its name, more between people, and the comma right after a name.
            var repoId = FindRepository(repo).Value;
            EditRepository(repoId, () => Browser.SetChecked("input[name=PostedSelectedAdministrators][value='" + id + "']", true));
            Go("Repository/Detail/" + repoId);
            var between = Browser.Eval<double>("(l => l[1].getBoundingClientRect().left - l[0].getBoundingClientRect().right)(document.querySelectorAll('.user-list .user-name'))");
            Assert.IsTrue(between >= 10, "room between people: " + between);
            var gap = Browser.Eval<double>("(a => a.nextElementSibling.getBoundingClientRect().left - a.getBoundingClientRect().right)(document.querySelector('.user-list .user-avatar.tiny'))");
            Assert.IsTrue(gap >= 3 && gap <= 8, "a little room between the picture and the name: " + gap);
            Assert.IsFalse(Browser.Text(".user-list").Contains(" ,"), "no space before a comma");
            using (var git = GitClient.Bundled())
            {
                git.Clone(GitUrl(repo, "admin", AdminPassword), "work").ExpectSuccess();
                git.Run("commit --allow-empty -m Stranger", "GIT_AUTHOR_NAME=Sam Stranger", "GIT_AUTHOR_EMAIL=sam@elsewhere.example").ExpectSuccess();
                // The address in another case still finds the user.
                git.Run("commit --allow-empty -m Known", "GIT_AUTHOR_NAME=Someone", "GIT_AUTHOR_EMAIL=" + name.ToUpperInvariant() + "@EXAMPLE.COM").ExpectSuccess();
                git.Push().ExpectSuccess();
            }
            const string authors = "Array.from(document.querySelectorAll('.commit .metadata .user-avatar')).map(e => e.tagName === 'IMG' ? e.getAttribute('src') : 'initials:' + e.textContent).join(' | ')";
            WithSetting("IsCommitAuthorAvatarVisible", true, () =>
            {
                WithSetting("UseGravatar", false, () =>
                {
                    Go("Repository/Commits/" + FindRepository(repo));
                    var shown = Browser.Eval<string>(authors).Split(new[] { " | " }, StringSplitOptions.None);
                    Assert.AreEqual(2, shown.Length, string.Join(" | ", shown));
                    StringAssert.Contains(shown[0], picture, "the newest commit's author is the user");
                    Assert.AreEqual("initials:SS", shown[1], "nobody has that address, and gravatar.com is off");
                });
                WithSetting("UseGravatar", true, () =>
                {
                    Go("Repository/Commits/" + FindRepository(repo));
                    var shown = Browser.Eval<string>(authors).Split(new[] { " | " }, StringSplitOptions.None);
                    StringAssert.Contains(shown[0], picture, "the user's own picture wins");
                    StringAssert.Contains(shown[1], "gravatar.com/avatar/");
                });
            });
            WithSetting("IsCommitAuthorAvatarVisible", false, () =>
            {
                Go("Repository/Commits/" + FindRepository(repo));
                Assert.AreEqual("", Browser.Eval<string>(authors), "no pictures next to commits");
            });
        }
    }
}
