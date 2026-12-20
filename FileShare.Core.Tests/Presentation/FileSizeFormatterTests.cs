using FileShare.Presentation;
using Xunit;

namespace FileShare.Core.Tests.Presentation;

public class FileSizeFormatterTests
{
    [Theory]
    [InlineData(0, "0.0B")]
    [InlineData(512, "512.0B")]
    [InlineData(1024, "1.0KB")]
    [InlineData(1536, "1.5KB")]
    [InlineData(1048576, "1.0MB")]
    [InlineData(1073741824, "1.0GB")]
    [InlineData(1099511627776, "1.0TB")]
    public void Format_UsesBinaryUnitsWithOneDecimal(long bytes, string expected)
    {
        Assert.Equal(expected, FileSizeFormatter.Format(bytes));
    }
}
