using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using QuickLocalization.Core;
using Xunit;

namespace QuickLocalization.Tests
{
    public class ManifestConsistencyTests
    {
        private static string GetQlRootDir()
        {
            // 测试输出目录默认位于 QuickLocalization\QuickLocalization.Tests\bin\Release
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Info.json")) &&
                    File.Exists(Path.Combine(dir.FullName, "ModFinderManifest.json")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate QuickLocalization root containing Info.json");
        }

        [Fact]
        public void Info_Repository_And_ModFinderManifest_AreConsistent()
        {
            string root = GetQlRootDir();
            var js = new JavaScriptSerializer();

            var info = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(root, "Info.json")));
            var repo = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(root, "Repository.json")));
            var mf = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(root, "ModFinderManifest.json")));

            string infoId = (string)info["Id"];
            string infoVer = (string)info["Version"];
            Assert.Equal("QuickLocalization", infoId);
            Assert.False(string.IsNullOrWhiteSpace(infoVer));
            Assert.True(info.ContainsKey("Repository"));

            var releases = (System.Collections.ArrayList)repo["Releases"];
            Assert.Single(releases);
            var rel0 = (Dictionary<string, object>)releases[0];
            Assert.Equal(infoId, rel0["Id"]);
            Assert.Equal(infoVer, rel0["Version"]);

            var mfId = (Dictionary<string, object>)mf["Id"];
            Assert.Equal(infoId, mfId["Id"]);
            Assert.Equal("UMM", mfId["Type"]);

            var mfVer = (Dictionary<string, object>)mf["Version"];
            var mfLatest = (Dictionary<string, object>)mfVer["Latest"];
            Assert.Equal(infoVer, mfLatest["Version"]);
            Assert.Equal(rel0["DownloadUrl"], mfLatest["Url"]);
            Assert.Equal(0, ModVersionComparer.Compare(infoVer, (string)mfLatest["Version"]));
        }
    }
}
