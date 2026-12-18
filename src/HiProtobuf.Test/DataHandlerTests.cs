/****************************************************************************
 * Description: Tests cleanup of generated data files on Windows.
 *
 * Document: https://github.com/hiramtan/HiProtobuf
 * Author: hiramtan@live.com
 ****************************************************************************/

using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using HiProtobuf.Lib;

namespace HiProtobuf.Test {
    [TestClass]
    public class DataHandlerTests {
        private string _folder;
        private string _file;

        [TestInitialize]
        public void CreateDataDirectory() {
            _folder = Path.Combine(Path.GetTempPath(), "HiProtobuf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            _file = Path.Combine(_folder, "Excel_FlockShieldInfo.dat");
            File.WriteAllText(_file, "old");
        }

        [TestCleanup]
        public void DeleteDataDirectory() {
            if (File.Exists(_file)) {
                File.SetAttributes(_file, FileAttributes.Normal);
            }
            if (Directory.Exists(_folder)) {
                Directory.Delete(_folder, true);
            }
        }

        [TestMethod]
        public void ResetDataDirectory_RemovesReadOnlyOutputAndAllowsAnotherExport() {
            File.SetAttributes(_file, FileAttributes.ReadOnly);

            DataHandler.ResetDataDirectory(_folder);
            Assert.AreEqual(0, Directory.GetFileSystemEntries(_folder).Length);
            File.WriteAllText(_file, "new");
            DataHandler.ResetDataDirectory(_folder);
            Assert.AreEqual(0, Directory.GetFileSystemEntries(_folder).Length);
        }

        [TestMethod]
        public void ResetDataDirectory_RetriesUntilReaderReleasesFile() {
            using (FileStream reader = File.OpenRead(_file))
            using (Timer release = new Timer(_ => reader.Dispose(), null, 100, Timeout.Infinite)) {
                DataHandler.ResetDataDirectory(_folder);
                Assert.AreEqual(0, Directory.GetFileSystemEntries(_folder).Length);
            }
        }

        [TestMethod]
        public void ResetDataDirectory_PropagatesPersistentSharingViolation() {
            using (FileStream reader = File.OpenRead(_file)) {
                IOException error = Assert.ThrowsException<IOException>(() => DataHandler.ResetDataDirectory(_folder));
                Assert.AreEqual(unchecked((int)0x80070020), error.HResult);
                Assert.AreEqual("old", File.ReadAllText(_file));
            }
        }
    }
}
