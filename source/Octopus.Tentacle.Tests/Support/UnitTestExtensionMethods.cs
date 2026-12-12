using Octopus.Tentacle.CommonTestUtils.Diagnostics;
using Octopus.Tentacle.Util;

namespace Octopus.Tentacle.Tests.Support
{
    public static class UnitTestExtensionMethods
    {
        
        public static TemporaryDirectory TemporaryDirectory(this UnitTest test)
        {
            return new TemporaryDirectory(test.OctopusFileSystemFileSystem());
        }

        public static OctopusPhysicalFileSystem OctopusFileSystemFileSystem(this UnitTest test)
        {
            return new OctopusPhysicalFileSystem(test.SystemLog());
        }

        public static SerilogSystemLog SystemLog(this UnitTest test)
        {
            return new SerilogSystemLog(test.Logger);
        }
    }
}