/****************************************************************************
 * Description: Tests process execution helpers.
 *
 * Document: https://github.com/hiramtan/HiProtobuf
 * Author: hiramtan@live.com
 ****************************************************************************/

using System;
using System.IO;
using HiProtobuf.Lib;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HiProtobuf.Test
{
    [TestClass]
    public class CommonTests
    {
        [TestMethod]
        [Timeout(10000)]
        public void Run_DrainsStandardOutputAndStandardErrorWithoutDeadlock()
        {
            string commandPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            const string arguments = "/d /c \"(for /L %i in (1,1,10000) do @echo error-line-%i 1>&2) & echo stdout-complete\"";

            string result = Common.Run(commandPath, arguments);

            StringAssert.Contains(result, "stdout-complete");
            StringAssert.Contains(result, "error-line-10000");
        }
    }
}
