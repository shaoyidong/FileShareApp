using FileShare.Presentation.Helpers;
using Xunit;

namespace FileShare.Core.Tests.Presentation;

public class FileSizeFormatterTests
{
    [Theory]
    [InlineData(0, "0B")]
    [InlineData(512, "512B")]
    [InlineData(1024, "1KB")]
    [InlineData(1536, "1.5KB")]
    [InlineData(1048576, "1MB")]
    [InlineData(1073741824, "1GB")]
    [InlineData(1099511627776, "1TB")]
    public void Format_UsesBinaryUnitsWithCompactDecimal(long bytes, string expected)
    {
        Assert.Equal(expected, FileSizeFormatter.Format(bytes));
    }
}