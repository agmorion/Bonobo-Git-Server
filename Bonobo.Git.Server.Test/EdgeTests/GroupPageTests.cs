using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    using TC = TestCategories;

    [TestClass]
    public class GroupPageTests : EdgeTestBase
    {
        private static string Row(string path)
        {
            return ".group-row[data-kind=group][data-path=\"" + path + "\"]";
        }

        private static string RepositoryRow(string name)
        {
            return ".group-row[data-kind=repository][data-name=\"" + name + "\"]";
        }

        private static void OpenTree()
        {
            Go("Group/Index");
            Browser.Click(".tree-expand-all");
        }

        /// <summary>Drags one row onto another.  DragEvents stand in for the mouse.</summary>
        private static void Drag(string from, string to)
        {
            Browser.Run("window.__data = new DataTransfer(); document.querySelector(" + EdgeBrowser.Js(from) +
                        ").dispatchEvent(new DragEvent('dragstart', {bubbles: true, cancelable: true, dataTransfer: __data}));");
            Browser.Run("var t = document.querySelector(" + EdgeBrowser.Js(to) + ");" +
                        "['dragover', 'drop'].forEach(n => t.dispatchEvent(new DragEvent(n, {bubbles: true, cancelable: true, dataTransfer: __data})));");
        }

        private static void WaitForDialog()
        {
            Browser.WaitFor("document.querySelector('.move-dialog').open && document.querySelector('.move-dialog-buttons button')");
        }

        private static void ConfirmMove()
        {
            Assert.IsFalse(Browser.Exists(".move-dialog .summary-error"), string.Join("; ", Browser.Texts(".move-dialog .summary-error")));
            Browser.AndWaitForPage(() => Browser.Click(".move-dialog-buttons .pure-button-primary"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void SubgroupsAndRepositoriesAppearInTheTree()
        {
            var name = Unique("grp");
            var repository = Unique("repo");
            var sub = CreateGroup("sub", CreateGroup(name));
            CreateRepository(repository, sub);
            OpenTree();
            Assert.IsTrue(Browser.Exists(Row(name)));
            Assert.IsTrue(Browser.Exists(Row(name + "/sub")));
            Assert.IsTrue(Browser.Exists(RepositoryRow(repository)));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OnlyMembersSeeAGroup()
        {
            var user = Unique("user");
            var userId = CreateUser(user);
            var name = Unique("grp");
            var id = CreateGroup(name);

            SignIn(user, UserPassword);
            Go("Group/Index");
            Assert.IsFalse(Browser.Exists(Row(name)));

            SignInAsAdmin();
            Go("Group/Members/" + id);
            Browser.Run("var f = Array.from(document.querySelectorAll('.group-member-add-row form')).find(x => x.elements.Kind.value === 'user');" +
                        "f.elements.MemberId.value = '" + userId + "'; f.elements.Role.value = Array.from(f.elements.Role.options)[0].value; f.setAttribute('data-add', '');");
            Browser.AndWaitForPage(() => Browser.Click("form[data-add] [type=submit]"));
            Assert.IsTrue(Browser.Exists(".summary-success"));

            SignIn(user, UserPassword);
            Go("Group/Index");
            Assert.IsTrue(Browser.Exists(Row(name)));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void DraggingMovesARepository()
        {
            var from = Unique("from");
            var to = Unique("to");
            var repository = Unique("repo");
            var id = CreateRepository(repository, CreateGroup(from));
            CreateGroup(to);

            OpenTree();
            Drag(RepositoryRow(repository), Row(to));
            WaitForDialog();
            ConfirmMove();

            Go("Repository/Detail/" + id);
            StringAssert.EndsWith(Browser.Text(".git-url-text"), "/" + to + "/" + repository + ".git");
            CollectionAssert.Contains(Browser.Texts(".old-paths code"), from + "/" + repository + ".git");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void DraggingMovesTheWholeSelection()
        {
            var from = Unique("from");
            var to = Unique("to");
            var repository = Unique("repo");
            var parent = CreateGroup(from);
            CreateGroup("sub", parent);
            CreateRepository(repository, parent);
            CreateGroup(to);

            OpenTree();
            Browser.Click(Row(from + "/sub") + " .move-select");
            Browser.Click(RepositoryRow(repository) + " .move-select");
            Drag(RepositoryRow(repository), Row(to));
            WaitForDialog();
            ConfirmMove();

            OpenTree();
            Assert.IsTrue(Browser.Exists(Row(to + "/sub")));
            Assert.IsFalse(Browser.Exists(Row(from + "/sub")));
            Assert.AreEqual(Browser.Eval<string>("document.querySelector('" + Row(to) + "').dataset.id"),
                Browser.Eval<string>("document.querySelector('" + RepositoryRow(repository) + "').dataset.parent"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void MoveSelectedMovesAGroupToTheTopLevel()
        {
            var from = Unique("from");
            var sub = Unique("sub");
            CreateGroup(sub, CreateGroup(from));

            OpenTree();
            Browser.Click(Row(from + "/" + sub) + " .move-select");
            Browser.Click(".move-open");
            Browser.WaitFor("document.querySelector('.move-destination select')");
            Browser.Select(".move-destination select", "");
            Browser.Click(".move-dialog-buttons .pure-button-primary");
            Browser.WaitFor("document.querySelector('.move-table')");
            ConfirmMove();

            Go("Group/Index");
            Assert.IsTrue(Browser.Exists(Row(sub)));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ANameClashMovesNothing()
        {
            var from = Unique("from");
            var to = Unique("to");
            CreateGroup("same", CreateGroup(from));
            CreateGroup("same", CreateGroup(to));

            OpenTree();
            Drag(Row(from + "/same"), Row(to));
            WaitForDialog();
            Assert.IsTrue(Browser.Exists(".move-dialog .summary-error"));
            Assert.IsTrue(Browser.Exists(".move-dialog .move-problem-text"));
            OpenTree();
            Assert.IsTrue(Browser.Exists(Row(from + "/same")));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void AGroupCannotBeDroppedIntoItsOwnSubgroup()
        {
            var name = Unique("grp");
            CreateGroup("sub", CreateGroup(name));
            OpenTree();
            Drag(Row(name), Row(name + "/sub"));
            Assert.IsFalse(Browser.Property<bool>(".move-dialog", "open"));
        }
    }
}
