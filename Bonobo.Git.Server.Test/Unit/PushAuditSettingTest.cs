using System;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Git.GitService;
using Bonobo.Git.Server.Git.GitService.ReceivePackHook;
using Bonobo.Git.Server.Git.GitService.ReceivePackHook.Hooks;
using Bonobo.Git.Server.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace Bonobo.Git.Server.Test.Unit
{
    /// <summary>
    /// Settings > Allow push auditing (config.xml PushAuditEnabled), which replaced web.config's
    /// IsPushAuditEnabled as the switch in 7.4.0.
    /// </summary>
    [TestClass]
    public class PushAuditSettingTest
    {
        [TestCleanup]
        public void Cleanup()
        {
            UserConfiguration.InitialiseForTest();
        }

        [TestMethod]
        public void UnsetFollowsWebConfig()
        {
            UserConfiguration.InitialiseForTest();
            Assert.IsNull(UserConfiguration.Current.PushAuditEnabled);
            // The test project's app.config has no IsPushAuditEnabled, so the old switch is off.
            Assert.IsFalse(AppSettings.IsPushAuditEnabled);
            Assert.IsFalse(UserConfiguration.Current.AuditsPushes);
        }

        [TestMethod]
        public void TheSettingWins()
        {
            UserConfiguration.InitialiseForTest();
            UserConfiguration.Current.PushAuditEnabled = true;
            Assert.IsTrue(UserConfiguration.Current.AuditsPushes);
            UserConfiguration.Current.PushAuditEnabled = false;
            Assert.IsFalse(UserConfiguration.Current.AuditsPushes);
        }

        [TestMethod]
        public void OldConfigFilesHaveNoValueAndNewOnesKeepIt()
        {
            var serializer = new XmlSerializer(typeof(UserConfiguration));
            const string old = "<?xml version=\"1.0\"?><Configuration><AllowAnonymousPush>false</AllowAnonymousPush>"
                + "<Repositories>Repositories</Repositories></Configuration>";
            var read = (UserConfiguration)serializer.Deserialize(new StringReader(old));
            Assert.IsNull(read.PushAuditEnabled);

            foreach (var value in new bool?[] { true, false })
            {
                var writer = new StringWriter();
                serializer.Serialize(writer, new UserConfiguration { PushAuditEnabled = value });
                var back = (UserConfiguration)serializer.Deserialize(new StringReader(writer.ToString()));
                Assert.AreEqual(value, back.PushAuditEnabled);
            }
        }

        [TestMethod]
        public void TheHookDoesNothingWhileAuditingIsOff()
        {
            var repositories = new Mock<IRepositoryRepository>();
            var hook = new AuditPusherToGitNotes(new NullReceivePackHook(), Mock.Of<IGitRepositoryLocator>(),
                repositories.Object, Mock.Of<IMembershipService>());
            var pack = new ParsedReceivePack("1", "repo", Enumerable.Empty<ReceivePackPktLine>(), "admin", DateTime.Now);

            UserConfiguration.InitialiseForTest();
            UserConfiguration.Current.PushAuditEnabled = false;
            hook.PostPackReceive(pack, new GitExecutionResult(false));
            repositories.Verify(r => r.GetRepository(It.IsAny<string>()), Times.Never());

            // Switched on in Settings: the next push looks at the repository's own Audit Pushes, without a restart.
            UserConfiguration.Current.PushAuditEnabled = true;
            hook.PostPackReceive(pack, new GitExecutionResult(false));
            repositories.Verify(r => r.GetRepository("repo"), Times.Once());
        }
    }
}
