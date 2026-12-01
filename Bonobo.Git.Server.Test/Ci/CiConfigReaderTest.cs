using System;
using System.Collections.Generic;
using System.Linq;
using Bonobo.Git.Server.Ci.Config;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Ci
{
    /// <summary>Reading CI files (CiConfigReader) and turning them into pipelines for one ref (CiPlanner).</summary>
    [TestClass]
    public class CiConfigReaderTest
    {
        private const string Main = ".gitlab-ci.yml";

        // ---- helpers ----

        private static CiDictionaryFileSource Files(string main, params string[] others)
        {
            var files = new Dictionary<string, string> { { Main, main } };
            for (var i = 0; i + 1 < others.Length; i += 2)
            {
                files[others[i]] = others[i + 1];
            }
            return new CiDictionaryFileSource(files);
        }

        private static CiContext Context(string refName = "master", bool tag = false, string source = "push", IList<string> changed = null)
        {
            var context = CiContext.For("tools/app", refName, tag, source, new string('a', 40), "master", "Commit title\n\nBody");
            context.ChangedPaths = changed;
            return context;
        }

        private static CiReadResult Read(string main, params string[] others)
        {
            return CiConfigReader.Read(Files(main, others), Main, Context());
        }

        private static CiConfig Valid(string main, params string[] others)
        {
            var result = Read(main, others);
            Assert.IsTrue(result.IsValid, "errors: " + string.Join("; ", result.Errors));
            return result.Config;
        }

        private static CiMessage Invalid(string main, params string[] others)
        {
            var result = Read(main, others);
            Assert.IsFalse(result.IsValid, "expected an error");
            return result.Errors[0];
        }

        private static void AssertError(string expectedPart, int line, string main, params string[] others)
        {
            var error = Invalid(main, others);
            StringAssert.Contains(error.Text, expectedPart, error.ToString());
            if (line > 0) Assert.AreEqual(line, error.Line, error.ToString());
        }

        private static CiJobDefinition Job(CiConfig config, string name)
        {
            var job = config.Jobs.SingleOrDefault(j => j.Name == name);
            Assert.IsNotNull(job, "no job " + name + "; jobs: " + string.Join(", ", config.Jobs.Select(j => j.Name)));
            return job;
        }

        private static string Plan(string main, CiContext context = null, params string[] others)
        {
            var files = Files(main, others);
            context = context ?? Context();
            var result = CiConfigReader.Read(files, Main, context);
            Assert.IsTrue(result.IsValid, "errors: " + string.Join("; ", result.Errors));
            return CiPlanner.Describe(CiPlanner.Plan(result.Config, context, files));
        }

        private static CiPlan PlanOf(string main, CiContext context = null)
        {
            var files = Files(main);
            context = context ?? Context();
            var result = CiConfigReader.Read(files, Main, context);
            Assert.IsTrue(result.IsValid, "errors: " + string.Join("; ", result.Errors));
            return CiPlanner.Plan(result.Config, context, files);
        }

        private static string Vars(IEnumerable<CiVariableDefinition> variables)
        {
            return string.Join(" ", variables.Select(v => v.Key + "=" + v.Value));
        }

        // ---- choosing the file ----

        [TestMethod]
        public void BonoboFileWinsOverGitLabFile()
        {
            Assert.AreEqual(".bonobo-ci.yml", CiConfigReader.FindCiFile(new CiDictionaryFileSource(new Dictionary<string, string> { { ".gitlab-ci.yml", "a" }, { ".bonobo-ci.yml", "b" } })));
            Assert.AreEqual(".gitlab-ci.yml", CiConfigReader.FindCiFile(new CiDictionaryFileSource(new Dictionary<string, string> { { ".gitlab-ci.yml", "a" } })));
            Assert.IsNull(CiConfigReader.FindCiFile(new CiDictionaryFileSource()));
        }

        // ---- YAML ----

        [TestMethod]
        public void SimpleFile()
        {
            var config = Valid("build:\n  script: make\n");
            var job = Job(config, "build");
            Assert.AreEqual("test", job.Stage, "the default stage");
            CollectionAssert.AreEqual(new[] { "make" }, job.Script);
            CollectionAssert.AreEqual(new[] { ".pre", "build", "test", "deploy", ".post" }, config.Stages);
            Assert.AreEqual(1, job.Line);
            Assert.AreEqual(Main, job.File);
        }

        [TestMethod]
        public void InvalidYamlReportsTheLine()
        {
            var error = Invalid("build:\n  script: make\n  tags: [a, b\n");
            StringAssert.StartsWith(error.Text, "not valid YAML");
            Assert.AreEqual(Main, error.File);
            Assert.IsTrue(error.Line >= 3, error.ToString());
        }

        [TestMethod]
        public void AnchorsAliasesAndMergeKeys()
        {
            var config = Valid(@"
.common: &common
  tags: [linux]
  variables:
    MODE: fast
build:
  <<: *common
  variables:
    MODE: slow
  script: &steps
    - make
test:
  <<: *common
  script: *steps
");
            CollectionAssert.AreEqual(new[] { "linux" }, Job(config, "build").Tags);
            Assert.AreEqual("MODE=slow", Vars(Job(config, "build").Variables), "keys written in the mapping win over merged ones");
            Assert.AreEqual("MODE=fast", Vars(Job(config, "test").Variables));
            CollectionAssert.AreEqual(new[] { "make" }, Job(config, "test").Script);
        }

        [TestMethod]
        public void MergeKeyWithAList()
        {
            var config = Valid(@"
.a: &a { tags: [a], timeout: 1h }
.b: &b { tags: [b] }
job:
  <<: [*a, *b]
  script: x
");
            CollectionAssert.AreEqual(new[] { "a" }, Job(config, "job").Tags, "earlier mappings win");
            Assert.AreEqual(3600, Job(config, "job").TimeoutSeconds);
        }

        [TestMethod]
        public void UnknownAliasIsAnError()
        {
            AssertError("unknown alias *nothing", 3, "job:\n  script: x\n  tags: *nothing\n");
        }

        [TestMethod]
        public void DuplicateKeysUseTheLastOneWithAWarning()
        {
            var result = Read("job:\n  script: one\n  script: two\n");
            Assert.IsTrue(result.IsValid);
            CollectionAssert.AreEqual(new[] { "two" }, Job(result.Config, "job").Script);
            Assert.IsTrue(result.Warnings.Any(w => w.Line == 3 && w.Text.Contains("appears twice")), string.Join("; ", result.Warnings));
        }

        [TestMethod]
        public void YesAndNoAreBooleansButQuotedTextIsNot()
        {
            var config = Valid("job:\n  script: x\n  allow_failure: yes\n  variables:\n    A: \"yes\"\n    B: yes\n    C: 1.10\n    D:\n");
            Assert.AreEqual(true, Job(config, "job").AllowFailure);
            Assert.AreEqual("A=yes B=true C=1.10 D=", Vars(Job(config, "job").Variables));
        }

        [TestMethod]
        public void ExpandingAliasesIsLimited()
        {
            var yaml = "a: &a [x, x, x, x, x, x, x, x, x, x]\n";
            var previous = "a";
            foreach (var name in new[] { "b", "c", "d", "e", "f", "g" })
            {
                yaml += name + ": &" + name + " [" + string.Join(", ", Enumerable.Repeat("*" + previous, 10)) + "]\n";
                previous = name;
            }
            StringAssert.Contains(Invalid(yaml).Text, "too large");
        }

        [TestMethod]
        public void UnknownTagsAreErrors()
        {
            AssertError("unknown YAML tag !secret", 2, "job:\n  script: !secret x\n");
        }

        [TestMethod]
        public void EmptyAndNonMappingFiles()
        {
            AssertError("empty", 0, "");
            AssertError("must be a mapping", 1, "- a\n- b\n");
            AssertError("more than one YAML document", 0, "job:\n  script: x\n---\nother: 1\n");
            AssertError("spec (inputs) isn't supported", 0, "spec:\n  inputs: {}\n---\njob:\n  script: x\n");
        }

        // ---- structure ----

        [TestMethod]
        public void StagesAreChecked()
        {
            var config = Valid("stages: [compile, check]\na:\n  stage: compile\n  script: x\nb:\n  stage: check\n  script: x\n");
            CollectionAssert.AreEqual(new[] { ".pre", "compile", "check", ".post" }, config.Stages);
            Assert.AreEqual(1, Job(config, "a").StageIndex);
            Assert.AreEqual(2, Job(config, "b").StageIndex);
            AssertError("stage deploy isn't in stages", 4, "stages: [compile]\na:\n  script: x\n  stage: deploy\n");
            AssertError("stage test isn't in stages", 2, "stages: [compile]\na:\n  script: x\n");
        }

        [TestMethod]
        public void PreAndPostStagesAreAlwaysThere()
        {
            var config = Valid("stages: [build]\nfirst:\n  stage: .pre\n  script: x\nlast:\n  stage: .post\n  script: x\nb:\n  stage: build\n  script: x\n");
            Assert.AreEqual(0, Job(config, "first").StageIndex);
            Assert.AreEqual(2, Job(config, "last").StageIndex);
        }

        [TestMethod]
        public void TypesIsTheOldNameOfStages()
        {
            var result = Read("types: [one]\na:\n  type: one\n  script: x\n");
            Assert.IsTrue(result.IsValid, string.Join("; ", result.Errors));
            Assert.AreEqual("one", Job(result.Config, "a").Stage);
            Assert.AreEqual(2, result.Warnings.Count);
        }

        [TestMethod]
        public void AFileNeedsVisibleJobs()
        {
            AssertError("no jobs", 0, "variables:\n  A: b\n");
            AssertError("no jobs", 0, ".template:\n  script: x\n");
        }

        [TestMethod]
        public void JobsMustBeMappingsWithAScript()
        {
            AssertError("read as a job, but it is a value", 3, "job:\n  script: x\nfoo: bar\n");
            AssertError("has no script", 1, "job:\n  stage: test\n");
            AssertError("has no script", 1, "job:\n  script: []\n");
        }

        [TestMethod]
        public void UnknownJobKeywordsAreErrors()
        {
            AssertError("job job: unknown keyword scirpt", 3, "job:\n  script: x\n  scirpt: y\n");
        }

        [TestMethod]
        public void ScriptsAreTextOrNestedLists()
        {
            var config = Valid(@"
.setup: &setup
  - one
  - two
job:
  before_script: prepare
  script:
    - *setup
    - three
  after_script: [clean]
");
            var job = Job(config, "job");
            CollectionAssert.AreEqual(new[] { "prepare" }, job.BeforeScript);
            CollectionAssert.AreEqual(new[] { "one", "two", "three" }, job.Script);
            CollectionAssert.AreEqual(new[] { "clean" }, job.AfterScript);
        }

        [TestMethod]
        public void AScriptLineWithColonSpaceExplainsTheQuotes()
        {
            AssertError("in quotes", 3, "job:\n  script:\n    - echo Result: ok\n");
        }

        [TestMethod]
        public void MultiLineScripts()
        {
            var config = Valid("job:\n  script:\n    - |\n      echo one\n      echo two\n");
            Assert.AreEqual("echo one\necho two\n", Job(config, "job").Script.Single());
        }

        // ---- defaults and inherit ----

        [TestMethod]
        public void DefaultsApplyUnlessTheJobSetsTheKeyword()
        {
            var config = Valid(@"
default:
  before_script: [setup]
  tags: [linux]
  timeout: 30m
  retry: 1
a:
  script: x
b:
  script: x
  tags: [windows]
");
            CollectionAssert.AreEqual(new[] { "setup" }, Job(config, "a").BeforeScript);
            CollectionAssert.AreEqual(new[] { "linux" }, Job(config, "a").Tags);
            Assert.AreEqual(1800, Job(config, "a").TimeoutSeconds);
            Assert.AreEqual(1, Job(config, "a").Retry.Max);
            CollectionAssert.AreEqual(new[] { "windows" }, Job(config, "b").Tags);
        }

        [TestMethod]
        public void OldTopLevelDefaults()
        {
            var config = Valid("before_script: [a]\nafter_script: [z]\nimage: ruby:3\njob:\n  script: x\n");
            CollectionAssert.AreEqual(new[] { "a" }, Job(config, "job").BeforeScript);
            CollectionAssert.AreEqual(new[] { "z" }, Job(config, "job").AfterScript);
            Assert.AreEqual("ruby:3", (string)Job(config, "job").Image["name"]);
        }

        [TestMethod]
        public void DefaultOnlyAllowsDefaultKeywords()
        {
            AssertError("default can't contain stage", 2, "default:\n  stage: build\njob:\n  script: x\n");
        }

        [TestMethod]
        public void InheritDefault()
        {
            var config = Valid(@"
default:
  before_script: [setup]
  tags: [linux]
none:
  inherit: { default: false }
  script: x
some:
  inherit: { default: [tags] }
  script: x
");
            Assert.AreEqual(0, Job(config, "none").BeforeScript.Count);
            Assert.AreEqual(0, Job(config, "none").Tags.Count);
            Assert.AreEqual(0, Job(config, "some").BeforeScript.Count);
            CollectionAssert.AreEqual(new[] { "linux" }, Job(config, "some").Tags);
        }

        [TestMethod]
        public void InheritVariables()
        {
            var plan = PlanOf(@"
variables: { A: '1', B: '2' }
all:
  script: x
none:
  inherit: { variables: false }
  script: x
some:
  inherit: { variables: [B] }
  variables: { C: '3' }
  script: x
");
            Assert.AreEqual("A=1 B=2", Vars(plan.Jobs.Single(j => j.Name == "all").Variables));
            Assert.AreEqual("", Vars(plan.Jobs.Single(j => j.Name == "none").Variables));
            Assert.AreEqual("B=2 C=3", Vars(plan.Jobs.Single(j => j.Name == "some").Variables));
        }

        // ---- job keywords ----

        [TestMethod]
        public void VariableForms()
        {
            var config = Valid(@"
variables:
  PLAIN: text
  NUMBER: 42
  FULL:
    value: v
    description: shown on the Run pipeline page
    expand: false
job:
  script: x
  variables:
    JOB: $PLAIN
");
            Assert.AreEqual("PLAIN=text NUMBER=42 FULL=v", Vars(config.Variables));
            Assert.IsFalse(config.Variables.Single(v => v.Key == "FULL").Expand);
            Assert.AreEqual("JOB=$PLAIN", Vars(Job(config, "job").Variables), "values are expanded by the runner, not here");
            AssertError("invalid variable name", 3, "job:\n  variables:\n    BAD-NAME: x\n  script: x\n");
            AssertError("description is only allowed for variables at the top", 4, "job:\n  variables:\n    A:\n      description: d\n  script: x\n");
            AssertError("must be a value, not a list", 3, "variables:\n  A:\n    - x\njob:\n  script: x\n");
        }

        [TestMethod]
        public void WhenAllowFailureTimeoutRetry()
        {
            var config = Valid(@"
job:
  script: x
  when: manual
  allow_failure:
    exit_codes: [2, 3]
  timeout: 1h 30m
  retry:
    max: 2
    when: [runner_system_failure, stuck_or_timeout_failure]
    exit_codes: 137
");
            var job = Job(config, "job");
            Assert.AreEqual("manual", job.When);
            Assert.AreEqual(false, job.AllowFailure);
            CollectionAssert.AreEqual(new[] { 2, 3 }, job.AllowFailureExitCodes);
            Assert.AreEqual(5400, job.TimeoutSeconds);
            Assert.AreEqual(2, job.Retry.Max);
            CollectionAssert.AreEqual(new[] { "runner_system_failure", "stuck_or_timeout_failure" }, job.Retry.When);
            CollectionAssert.AreEqual(new[] { 137 }, job.Retry.ExitCodes);

            AssertError("when must be one of", 3, "job:\n  script: x\n  when: sometimes\n");
            AssertError("isn't a duration", 3, "job:\n  script: x\n  timeout: soon\n");
            AssertError("must be 0, 1 or 2", 3, "job:\n  script: x\n  retry: 3\n");
            AssertError("unknown failure reason", 4, "job:\n  script: x\n  retry:\n    when: sometimes\n");
            AssertError("must be true or false", 3, "job:\n  script: x\n  allow_failure: maybe\n");
        }

        [TestMethod]
        public void DelayedJobsStartAtOnceWithAWarning()
        {
            var result = Read("job:\n  script: x\n  when: delayed\n  start_in: 5 minutes\n");
            Assert.IsTrue(result.IsValid);
            Assert.AreEqual("on_success", Job(result.Config, "job").When);
            Assert.IsTrue(result.Warnings.Any(w => w.Text.Contains("delayed jobs start at once")));
        }

        [TestMethod]
        public void Artifacts()
        {
            var config = Valid(@"
build:
  script: x
  artifacts:
    name: binaries
    paths: [bin/, 'out/*.exe']
    exclude: [bin/*.pdb]
    when: always
    expire_in: 1 week
    untracked: false
keep:
  script: x
  artifacts:
    paths: [a]
    expire_in: never
");
            var a = Job(config, "build").Artifacts;
            Assert.AreEqual("binaries", a.Name);
            CollectionAssert.AreEqual(new[] { "bin/", "out/*.exe" }, a.Paths);
            CollectionAssert.AreEqual(new[] { "bin/*.pdb" }, a.Exclude);
            Assert.AreEqual("always", a.When);
            Assert.AreEqual(604800, a.ExpireInSeconds);
            Assert.IsTrue(Job(config, "keep").Artifacts.Never);
            AssertError("unknown keyword path", 4, "job:\n  script: x\n  artifacts:\n    path: [a]\n");
        }

        [TestMethod]
        public void ArtifactReportsAreIgnoredWithAWarning()
        {
            var result = Read("job:\n  script: x\n  artifacts:\n    reports:\n      junit: report.xml\n");
            Assert.IsTrue(result.IsValid);
            Assert.IsTrue(result.Warnings.Any(w => w.Line == 4 && w.Text.Contains("reports is ignored")));
        }

        [TestMethod]
        public void ImageServicesAndCacheArePassedOn()
        {
            var config = Valid(@"
job:
  script: x
  image: { name: node:20, entrypoint: [''] }
  services: [postgres:16, { name: redis, alias: cache }]
  cache:
    key: deps
    paths: [node_modules/]
");
            var job = Job(config, "job");
            Assert.AreEqual("node:20", (string)job.Image["name"]);
            Assert.AreEqual(2, job.Services.Count());
            Assert.AreEqual("postgres:16", (string)job.Services[0]["name"]);
            Assert.AreEqual("cache", (string)job.Services[1]["alias"]);
            Assert.AreEqual("deps", (string)job.Cache[0]["key"]);
        }

        [TestMethod]
        public void IgnoredKeywordsWarn()
        {
            var result = Read("deploy:\n  script: x\n  environment: production\n  interruptible: true\n  coverage: '/\\d+%/'\n");
            Assert.IsTrue(result.IsValid, string.Join("; ", result.Errors));
            Assert.AreEqual(3, result.Warnings.Count, string.Join("; ", result.Warnings));
            Assert.IsTrue(result.Warnings[0].Text.Contains("environment is ignored"));
            Assert.AreEqual(3, result.Warnings[0].Line);
        }

        [TestMethod]
        public void KeywordsThatWouldChangeWhatRunsAreErrors()
        {
            AssertError("trigger", 3, "job:\n  script: x\n  trigger: other/project\n");
            AssertError("secrets", 3, "job:\n  script: x\n  secrets: {}\n");
            AssertError("id_tokens", 3, "job:\n  script: x\n  id_tokens: {}\n");
            AssertError("kubernetes isn't supported", 4, "job:\n  script: x\n  only:\n    kubernetes: active\n");
        }

        [TestMethod]
        public void RulesCantBeMixedWithOnly()
        {
            AssertError("rules can't be used together with only", 3, "job:\n  script: x\n  rules: [{ when: always }]\n  only: [main]\n");
        }

        // ---- include ----

        [TestMethod]
        public void LocalIncludesAreMergedUnderTheMainFile()
        {
            var config = Valid(
                "include: ci/build.yml\nvariables:\n  MODE: main\ntest:\n  script: test\n",
                "ci/build.yml", "variables:\n  MODE: included\n  OTHER: yes\nbuild:\n  stage: build\n  script: make\n");
            Assert.AreEqual("MODE=main OTHER=true", Vars(config.Variables), "the main file wins");
            Assert.AreEqual("build", Job(config, "build").Stage);
            Assert.AreEqual("ci/build.yml", Job(config, "build").File);
            CollectionAssert.AreEqual(new[] { Main, "ci/build.yml" }, config.Files);
        }

        [TestMethod]
        public void IncludeForms()
        {
            Valid("include:\n  - '/ci/a.yml'\n  - local: ci/b.yaml\njob:\n  script: x\n",
                "ci/a.yml", "a:\n  script: a\n", "ci/b.yaml", "b:\n  script: b\n");
            Valid("include: { local: ci/a.yml }\n", "ci/a.yml", "a:\n  script: a\n");
        }

        [TestMethod]
        public void IncludesThatArentLocalFilesAreErrors()
        {
            AssertError("URL", 1, "include: https://example.com/ci.yml\njob:\n  script: x\n");
            AssertError("remote", 2, "include:\n  - remote: https://example.com/ci.yml\njob:\n  script: x\n");
            AssertError("template", 2, "include:\n  - template: Auto-DevOps.gitlab-ci.yml\njob:\n  script: x\n");
            AssertError("another repository", 2, "include:\n  - project: group/other\n    file: ci.yml\njob:\n  script: x\n");
            AssertError("component", 2, "include:\n  - component: example.com/c/c@1\njob:\n  script: x\n");
            AssertError("doesn't exist", 1, "include: missing.yml\njob:\n  script: x\n");
            AssertError("must end in .yml or .yaml", 1, "include: ci/build.txt\njob:\n  script: x\n");
            AssertError("can't contain . or ..", 1, "include: ../outside.yml\njob:\n  script: x\n");
        }

        [TestMethod]
        public void ErrorsInIncludedFilesNameThatFile()
        {
            var error = Invalid("include: ci/a.yml\njob:\n  script: x\n", "ci/a.yml", "a:\n  script: x\n  bogus: 1\n");
            Assert.AreEqual("ci/a.yml", error.File);
            Assert.AreEqual(3, error.Line);
        }

        [TestMethod]
        public void IncludeWildcards()
        {
            var config = Valid("include: 'ci/*.yml'\n",
                "ci/b.yml", "b:\n  script: b\n", "ci/a.yml", "a:\n  script: a\n", "ci/deep/c.yml", "c:\n  script: c\n");
            CollectionAssert.AreEqual(new[] { "a", "b" }, config.Jobs.Select(j => j.Name).ToList(), "sorted, one folder only");
            AssertError("no files match", 1, "include: 'none/*.yml'\njob:\n  script: x\n");
        }

        [TestMethod]
        public void NestedAndRepeatedIncludes()
        {
            var config = Valid("include: [a.yml, b.yml]\n",
                "a.yml", "include: b.yml\na:\n  script: a\n",
                "b.yml", "include: a.yml\nb:\n  script: b\n");
            Assert.AreEqual(2, config.Jobs.Count, "each file is read once, so including in a circle ends");
        }

        [TestMethod]
        public void IncludeRules()
        {
            const string main = "include:\n  - local: deploy.yml\n    rules:\n      - if: $CI_COMMIT_BRANCH == \"release\"\njob:\n  script: x\n";
            var files = Files(main, "deploy.yml", "deploy:\n  script: deploy\n");
            Assert.AreEqual(1, CiConfigReader.Read(files, Main, Context("master")).Config.Jobs.Count);
            Assert.AreEqual(2, CiConfigReader.Read(files, Main, Context("release")).Config.Jobs.Count);
        }

        // ---- extends ----

        [TestMethod]
        public void ExtendsMergesMappingsAndReplacesTheRest()
        {
            var config = Valid(@"
.base:
  stage: build
  script: [base]
  tags: [linux, docker]
  variables: { A: base, B: base }
job:
  extends: .base
  script: [own]
  variables: { B: own }
");
            var job = Job(config, "job");
            Assert.AreEqual("build", job.Stage);
            CollectionAssert.AreEqual(new[] { "own" }, job.Script, "lists are replaced");
            CollectionAssert.AreEqual(new[] { "linux", "docker" }, job.Tags);
            Assert.AreEqual("A=base B=own", Vars(job.Variables), "mappings are merged");
        }

        [TestMethod]
        public void ExtendsSeveralAndChains()
        {
            var config = Valid(@"
.a: { script: [a], tags: [a] }
.b: { extends: .a, tags: [b], timeout: 10m }
.c: { variables: { C: c } }
job:
  extends: [.b, .c]
");
            var job = Job(config, "job");
            CollectionAssert.AreEqual(new[] { "a" }, job.Script);
            CollectionAssert.AreEqual(new[] { "b" }, job.Tags);
            Assert.AreEqual(600, job.TimeoutSeconds);
            Assert.AreEqual("C=c", Vars(job.Variables));
        }

        [TestMethod]
        public void ExtendsErrors()
        {
            AssertError("extends refers to .nothing, which isn't defined", 2, "job:\n  extends: .nothing\n  script: x\n");
            AssertError("circle", 0, ".a:\n  extends: .b\n.b:\n  extends: .a\njob:\n  extends: .a\n  script: x\n");
        }

        [TestMethod]
        public void ExtendsAcrossIncludes()
        {
            var config = Valid("include: templates.yml\njob:\n  extends: .template\n", "templates.yml", ".template:\n  script: from-template\n");
            CollectionAssert.AreEqual(new[] { "from-template" }, Job(config, "job").Script);
        }

        // ---- !reference ----

        [TestMethod]
        public void References()
        {
            var config = Valid(@"
.setup:
  script: [one, two]
  variables: { A: a }
.rules:
  rules:
    - if: $CI_COMMIT_TAG
job:
  script:
    - !reference [.setup, script]
    - three
  variables: !reference [.setup, variables]
  rules:
    - !reference [.rules, rules]
    - when: manual
");
            var job = Job(config, "job");
            CollectionAssert.AreEqual(new[] { "one", "two", "three" }, job.Script);
            Assert.AreEqual("A=a", Vars(job.Variables));
            Assert.AreEqual(2, job.Rules.Count);
            Assert.AreEqual("$CI_COMMIT_TAG", job.Rules[0].If.Text);
        }

        [TestMethod]
        public void ReferencesSeeExtendedJobs()
        {
            var config = Valid(".a: { script: [a] }\n.b: { extends: .a }\njob:\n  script: !reference [.b, script]\n");
            CollectionAssert.AreEqual(new[] { "a" }, Job(config, "job").Script);
        }

        [TestMethod]
        public void UnknownReferencesAreErrors()
        {
            AssertError("!reference [.none, script] refers to something that isn't defined", 2, "job:\n  script: !reference [.none, script]\n");
            AssertError("!reference must be followed by a list", 2, "job:\n  script: !reference .none\n");
        }

        // ---- parallel ----

        [TestMethod]
        public void ParallelNumber()
        {
            var config = Valid("test:\n  script: x\n  parallel: 3\n");
            CollectionAssert.AreEqual(new[] { "test 1/3", "test 2/3", "test 3/3" }, config.Jobs.Select(j => j.Name).ToList());
            Assert.AreEqual("CI_NODE_INDEX=2 CI_NODE_TOTAL=3", Vars(Job(config, "test 2/3").Variables));
            Assert.AreEqual("test", Job(config, "test 2/3").BaseName);
            AssertError("parallel must be a number from 1 to 200", 3, "test:\n  script: x\n  parallel: 201\n");
        }

        [TestMethod]
        public void ParallelMatrix()
        {
            var config = Valid(@"
build:
  script: x
  variables: { MODE: release }
  parallel:
    matrix:
      - OS: [linux, windows]
        ARCH: [amd64, arm64]
      - OS: macos
");
            CollectionAssert.AreEqual(new[]
            {
                "build: [linux, amd64]", "build: [linux, arm64]", "build: [windows, amd64]", "build: [windows, arm64]", "build: [macos]"
            }, config.Jobs.Select(j => j.Name).ToList());
            Assert.AreEqual("MODE=release OS=windows ARCH=arm64 CI_NODE_INDEX=4 CI_NODE_TOTAL=5", Vars(Job(config, "build: [windows, arm64]").Variables));
        }

        [TestMethod]
        public void ParallelMatrixIsLimited()
        {
            var values = "[" + string.Join(", ", Enumerable.Range(1, 15)) + "]";
            AssertError("more than 200 jobs", 3, "job:\n  script: x\n  parallel:\n    matrix:\n      - A: " + values + "\n        B: " + values + "\n");
        }

        [TestMethod]
        public void NeedingAParallelJobNeedsEveryCopy()
        {
            var plan = PlanOf("build:\n  stage: build\n  script: x\n  parallel: 2\ntest:\n  script: x\n  needs: [build]\n");
            CollectionAssert.AreEqual(new[] { "build 1/2", "build 2/2" }, plan.Jobs.Single(j => j.Name == "test").Needs.Select(n => n.Job).ToList());
        }

        // ---- needs and dependencies ----

        [TestMethod]
        public void Needs()
        {
            var config = Valid(@"
lint:
  stage: build
  script: x
build:
  stage: build
  script: x
test:
  script: x
  needs:
    - build
    - job: lint
      artifacts: false
    - job: docs
      optional: true
first:
  stage: deploy
  script: x
  needs: []
");
            var needs = Job(config, "test").Needs;
            Assert.AreEqual("build lint docs", string.Join(" ", needs.Select(n => n.Job)));
            Assert.IsTrue(needs[0].Artifacts);
            Assert.IsFalse(needs[1].Artifacts);
            Assert.IsTrue(needs[2].Optional);
            Assert.AreEqual(0, Job(config, "first").Needs.Count);
            Assert.IsNull(Job(config, "lint").Needs);
        }

        [TestMethod]
        public void NeedsErrors()
        {
            AssertError("needs build, which isn't defined", 1, "test:\n  script: x\n  needs: [build]\n");
            AssertError("can't need itself", 1, "test:\n  script: x\n  needs: [test]\n");
            AssertError("circle", 0, "a:\n  script: x\n  needs: [b]\nb:\n  script: x\n  needs: [a]\n");
            AssertError("other pipelines or repositories", 5, "test:\n  script: x\n  needs:\n    - job: build\n      project: other/repo\n");
        }

        [TestMethod]
        public void Dependencies()
        {
            var config = Valid("build:\n  stage: build\n  script: x\ntest:\n  script: x\n  dependencies: [build]\nnone:\n  script: x\n  dependencies: []\n");
            CollectionAssert.AreEqual(new[] { "build" }, Job(config, "test").Dependencies);
            Assert.AreEqual(0, Job(config, "none").Dependencies.Count);
            Assert.IsNull(Job(config, "build").Dependencies);
            AssertError("dependencies: test isn't a job of an earlier stage", 1, "build:\n  stage: build\n  script: x\n  dependencies: [test]\ntest:\n  script: x\n");
            AssertError("must also be in needs", 4, "build:\n  stage: build\n  script: x\ntest:\n  script: x\n  needs: []\n  dependencies: [build]\n");
        }

        // ---- planning: rules ----

        [TestMethod]
        public void RulesChooseJobs()
        {
            const string yaml = @"
build:
  script: x
  rules:
    - if: $CI_COMMIT_BRANCH == $CI_DEFAULT_BRANCH
deploy:
  stage: deploy
  script: x
  rules:
    - if: $CI_COMMIT_TAG
      when: manual
    - when: never
always:
  script: x
";
            Assert.AreEqual("test: build, always", Plan(yaml, Context("master")));
            Assert.AreEqual("test: always", Plan(yaml, Context("feature")));
            Assert.AreEqual("test: always\ndeploy: deploy (manual)", Plan(yaml, Context("v1.0", tag: true)));
        }

        [TestMethod]
        public void ManualJobsMayFailUnlessARuleMadeThemManual()
        {
            var plan = PlanOf("a:\n  script: x\n  when: manual\nb:\n  script: x\n  rules:\n    - when: manual\nc:\n  script: x\n  when: manual\n  rules:\n    - if: $CI\n");
            Assert.IsTrue(plan.Jobs.Single(j => j.Name == "a").AllowFailure, "job-level manual");
            Assert.IsFalse(plan.Jobs.Single(j => j.Name == "b").AllowFailure, "manual from a rule");
            Assert.AreEqual("manual", plan.Jobs.Single(j => j.Name == "c").When, "the job's when applies when the rule has none");
            Assert.IsTrue(plan.Jobs.Single(j => j.Name == "c").AllowFailure);
        }

        [TestMethod]
        public void RuleVariablesAndAllowFailure()
        {
            var plan = PlanOf(@"
variables: { LEVEL: low }
job:
  script: x
  variables: { MODE: normal }
  rules:
    - if: $LEVEL == ""low""
      variables: { MODE: careful }
      allow_failure: true
");
            var job = plan.Jobs.Single();
            Assert.AreEqual("LEVEL=low MODE=careful", Vars(job.Variables));
            Assert.IsTrue(job.AllowFailure);
        }

        [TestMethod]
        public void RulesSeeExpandedFileVariablesAndSettingsWin()
        {
            const string yaml = "variables:\n  TARGET: $CI_COMMIT_BRANCH-build\njob:\n  script: x\n  rules:\n    - if: $TARGET == \"master-build\"\n";
            Assert.AreEqual("test: job", Plan(yaml, Context("master")));
            var context = Context("master");
            context.Settings["TARGET"] = "other";
            StringAssert.StartsWith(Plan(yaml, context), "no pipeline");
        }

        [TestMethod]
        public void RulesChangesAndExists()
        {
            const string yaml = @"
docs:
  script: x
  rules:
    - changes: ['docs/**/*.md']
app:
  script: x
  rules:
    - exists: [package.json]
other:
  script: x
";
            Assert.AreEqual("test: docs, other", Plan(yaml, Context(changed: new[] { "docs/guide/a.md" })));
            Assert.AreEqual("test: other", Plan(yaml, Context(changed: new[] { "src/a.cs" })));
            Assert.AreEqual("test: docs, other", Plan(yaml, Context(changed: null)), "unknown changes count as changed");
            Assert.AreEqual("test: docs, app, other", Plan(yaml, Context(changed: null), "package.json", "{}"));
            AssertError("compare_to isn't supported", 5, "job:\n  script: x\n  rules:\n    - changes:\n        compare_to: main\n        paths: [a]\n");
        }

        [TestMethod]
        public void InvalidRuleExpressionsAreErrors()
        {
            AssertError("rules: if:", 4, "job:\n  script: x\n  rules:\n    - if: $A = \"b\"\n");
            AssertError("unknown keyword unless", 4, "job:\n  script: x\n  rules:\n    - unless: $A\n");
        }

        [TestMethod]
        public void WorkflowRules()
        {
            const string yaml = @"
workflow:
  rules:
    - if: $CI_COMMIT_MESSAGE =~ /\[wip\]/
      when: never
    - if: $CI_COMMIT_BRANCH
      variables: { KIND: branch }
job:
  script: x
";
            var plan = PlanOf(yaml);
            Assert.IsTrue(plan.Created);
            Assert.AreEqual("KIND=branch", Vars(plan.Jobs.Single().Variables));
            Assert.IsFalse(PlanOf(yaml, Context("v1", tag: true)).Created);
            var wip = Context();
            wip.Predefined["CI_COMMIT_MESSAGE"] = "Half done [wip]";
            Assert.IsFalse(PlanOf(yaml, wip).Created);
            AssertError("must be one of always, never", 4, "workflow:\n  rules:\n    - if: $CI\n      when: manual\njob:\n  script: x\n");
        }

        [TestMethod]
        public void NeedsLeftOutByRules()
        {
            const string yaml = "build:\n  stage: build\n  script: x\n  rules:\n    - if: $CI_COMMIT_TAG\ntest:\n  script: x\n  needs: [build]\n";
            var plan = PlanOf(yaml);
            Assert.IsFalse(plan.Created);
            StringAssert.Contains(plan.Errors.Single().Text, "the rules leave build out");
            var optional = PlanOf("build:\n  stage: build\n  script: x\n  rules:\n    - if: $CI_COMMIT_TAG\ntest:\n  script: x\n  needs: [{ job: build, optional: true }]\n");
            Assert.IsTrue(optional.Created);
            Assert.AreEqual(0, optional.Jobs.Single().Needs.Count);
        }

        [TestMethod]
        public void RuleNeedsReplaceTheJobsNeeds()
        {
            var plan = PlanOf("a:\n  stage: build\n  script: x\nb:\n  stage: build\n  script: x\nc:\n  script: x\n  needs: [a]\n  rules:\n    - if: $CI\n      needs: [b]\n");
            Assert.AreEqual("b", plan.Jobs.Single(j => j.Name == "c").Needs.Single().Job);
        }

        [TestMethod]
        public void OnlyPreAndPostMakesNoPipeline()
        {
            var plan = PlanOf("a:\n  stage: .pre\n  script: x\nb:\n  script: x\n  rules:\n    - if: $CI_COMMIT_TAG\n");
            Assert.IsFalse(plan.Created);
            StringAssert.Contains(plan.Reason, ".pre and .post");
        }

        // ---- planning: only and except ----

        [TestMethod]
        public void OnlyAndExcept()
        {
            const string yaml = @"
default_only:
  script: x
main_only:
  script: x
  only: [master]
release_branches:
  script: x
  only: ['/^release-.*$/']
not_tags:
  script: x
  except: [tags]
tags_only:
  script: x
  only: [tags]
web_only:
  script: x
  only: [web]
this_repo:
  script: x
  only: [master@tools/app]
other_repo:
  script: x
  only: [master@other/app]
";
            Assert.AreEqual("test: default_only, main_only, not_tags, this_repo", Plan(yaml, Context("master")));
            Assert.AreEqual("test: default_only, release_branches, not_tags", Plan(yaml, Context("release-2")));
            Assert.AreEqual("test: default_only, tags_only", Plan(yaml, Context("v1", tag: true)));
            Assert.AreEqual("test: default_only, main_only, not_tags, web_only, this_repo", Plan(yaml, Context("master", source: "web")));
        }

        [TestMethod]
        public void OnlyVariablesAndChanges()
        {
            const string yaml = @"
flagged:
  script: x
  only:
    variables: [$DEPLOY == ""yes""]
docs:
  script: x
  only:
    refs: [branches]
    changes: [docs/*]
";
            var context = Context(changed: new[] { "src/a" });
            StringAssert.StartsWith(Plan(yaml, context), "no pipeline");
            context.Settings["DEPLOY"] = "yes";
            Assert.AreEqual("test: flagged", Plan(yaml, context));
            Assert.AreEqual("test: docs", Plan(yaml, Context(changed: new[] { "docs/x" })));
        }

        // ---- predefined variables ----

        [TestMethod]
        public void PredefinedVariables()
        {
            var branch = CiContext.For("tools/sub/app", "Feature/Big_Thing", false, "push", "0123456789abcdef", "main", "Title line\r\nmore");
            Assert.AreEqual("Feature/Big_Thing", branch.Predefined["CI_COMMIT_BRANCH"]);
            Assert.IsFalse(branch.Predefined.ContainsKey("CI_COMMIT_TAG"));
            Assert.AreEqual("feature-big-thing", branch.Predefined["CI_COMMIT_REF_SLUG"]);
            Assert.AreEqual("01234567", branch.Predefined["CI_COMMIT_SHORT_SHA"]);
            Assert.AreEqual("Title line", branch.Predefined["CI_COMMIT_TITLE"]);
            Assert.AreEqual("app", branch.Predefined["CI_PROJECT_NAME"]);
            Assert.AreEqual("tools/sub", branch.Predefined["CI_PROJECT_NAMESPACE"]);
            var tag = CiContext.For("app", "v1.0", true, "push", null, null, null);
            Assert.AreEqual("v1.0", tag.Predefined["CI_COMMIT_TAG"]);
            Assert.IsFalse(tag.Predefined.ContainsKey("CI_COMMIT_BRANCH"));
            Assert.AreEqual("", tag.Predefined["CI_PROJECT_NAMESPACE"]);
        }

        // ---- robustness ----

        private sealed class BrokenSource : ICiFileSource
        {
            private readonly string _main;
            public BrokenSource(string main) { _main = main; }
            public string ReadFile(string path)
            {
                if (path == "huge.yml" || path == ".bonobo-ci.yml") throw new CiConfigException(new CiMessage(path, 0, "the file is larger than 1 MB"));
                return path == Main ? _main : null;
            }
            public IEnumerable<string> AllFiles() { throw new InvalidOperationException("the repository went away"); }
        }

        [TestMethod]
        public void InvalidFilePatternsMatchNothing()
        {
            Assert.IsFalse(CiGlob.IsMatch("[z-a].yml", "a.yml"));
            Assert.AreEqual("test: other", Plan("job:\n  script: x\n  rules:\n    - exists: ['[z-a]*']\nother:\n  script: x\n", null, "a.txt", "x"));
        }

        [TestMethod]
        public void UnexpectedFailuresBecomeErrors()
        {
            var result = CiConfigReader.Read(new BrokenSource("include: 'ci/*.yml'\njob:\n  script: x\n"), Main, Context());
            Assert.IsFalse(result.IsValid);
            StringAssert.Contains(result.Errors.Single().Text, "the repository went away");
        }

        [TestMethod]
        public void AnUnreadableCiFileIsStillFoundAndReported()
        {
            Assert.AreEqual(".bonobo-ci.yml", CiConfigReader.FindCiFile(new BrokenSource(null)), "too large, but there");
            var result = CiConfigReader.Read(new BrokenSource("include: huge.yml\njob:\n  script: x\n"), Main, Context());
            Assert.AreEqual("huge.yml: the file is larger than 1 MB", result.Errors.Single().ToString());
        }

        // ---- a realistic file ----

        [TestMethod]
        public void ARealisticFile()
        {
            const string yaml = @"
stages: [build, test, package]

variables:
  CONFIGURATION: Release

default:
  tags: [windows, pwsh]
  before_script:
    - $env:PATH = ""C:\Tools;$env:PATH""

.only-default: &only-default
  rules:
    - if: $CI_COMMIT_BRANCH == $CI_DEFAULT_BRANCH
    - if: $CI_COMMIT_BRANCH =~ /^feature\//
    - if: $CI_COMMIT_TAG

build:
  stage: build
  <<: *only-default
  script:
    - msbuild Bonobo.Git.Server.sln -p:Configuration=$env:CONFIGURATION
  artifacts:
    paths: [Bonobo.Git.Server/bin/]
    expire_in: 2 days

unit-tests:
  stage: test
  <<: *only-default
  needs: [build]
  script:
    - vstest.console.exe Bonobo.Git.Server.Test.dll
  retry: 1

package:
  stage: package
  rules:
    - if: $CI_COMMIT_TAG
  script: [deploy/build-package.sh]
  environment: release
";
            Assert.AreEqual("build: build\ntest: unit-tests", Plan(yaml, Context("master")));
            Assert.AreEqual("build: build\ntest: unit-tests", Plan(yaml, Context("feature/x")));
            StringAssert.StartsWith(Plan(yaml, Context("hotfix")), "no pipeline");
            Assert.AreEqual("build: build\ntest: unit-tests\npackage: package", Plan(yaml, Context("v7.0.0", tag: true)));
            var build = Job(Valid(yaml), "build");
            CollectionAssert.AreEqual(new[] { "windows", "pwsh" }, build.Tags);
            Assert.AreEqual("$env:PATH = \"C:\\Tools;$env:PATH\"", build.BeforeScript.Single());
            Assert.AreEqual(172800, build.Artifacts.ExpireInSeconds);
        }
    }
}
