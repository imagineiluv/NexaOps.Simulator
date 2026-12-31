using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class PathToolsTests
    {
        [Theory]
        [InlineData(@"C:\a", true)]
        [InlineData("C:/a", true)]
        [InlineData(@"\\server\share", true)]
        [InlineData(@"\\?\C:\a", true)]
        [InlineData("C:a", false)]
        [InlineData("C:", false)]
        [InlineData(@"\a", false)]
        [InlineData("a", false)]
        [InlineData("", false)]
        [InlineData(@"1:\a", false)]
        public void Only_a_path_that_never_changes_is_fully_qualified(string path, bool expected) => Assert.Equal(expected, PathTools.IsFullyQualified(path));

        [Theory]
        [InlineData(@"C:\a", @"C:\a\b\c.json", @"b\c.json")]
        [InlineData(@"C:\a\", @"c:\A\c.json", "c.json")]
        [InlineData(@"C:\a\b", @"C:\a\c.json", @"..\c.json")]
        [InlineData(@"C:\a", @"C:\ab\c.json", @"..\ab\c.json")]
        [InlineData(@"C:\a", @"C:\a", ".")]
        [InlineData(@"C:\a", @"D:\a", @"D:\a")]
        public void The_way_from_a_folder_to_a_file(string folder, string path, string expected) => Assert.Equal(expected, PathTools.Relative(folder, path));

        [Theory]
        [InlineData(@"C:\a\", @"C:\a")]
        [InlineData(@"C:\a", @"C:\a")]
        [InlineData(@"C:\", @"C:\")]
        public void The_last_separator_goes_but_the_drive_stays(string path, string expected) => Assert.Equal(expected, PathTools.TrimEndingSeparator(path));

        [Fact]
        public void A_program_gets_the_arguments_as_they_were()
        {
            string[] arguments = { "check", @"C:\한 글\a b.yaml", "", "say \"hi\"", @"C:\end\", @"C:\end with space\", @"a\""b", "tab\there" };
            Assert.Equal(arguments, Split("program.exe " + PathTools.CommandLine(arguments), 1));
        }

        private static string[] Split(string line, int skip)
        {
            IntPtr list = CommandLineToArgvW(line, out int count);
            if (list == IntPtr.Zero) throw new Win32Exception();
            try
            {
                var found = new string[count - skip];
                for (int at = 0; at < found.Length; at++) found[at] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, (at + skip) * IntPtr.Size))!;
                return found;
            }
            finally
            {
                LocalFree(list);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CommandLineToArgvW(string line, out int count);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}
