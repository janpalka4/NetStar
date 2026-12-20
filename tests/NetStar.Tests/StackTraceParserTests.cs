using NetStar.Core.Debug;
using Xunit;

namespace NetStar.Tests;

public sealed class StackTraceParserTests
{
    [Fact]
    public void Parse_EnglishStackTraceWithInnerExceptionAndAsyncBoundary()
    {
        var trace = """
            System.InvalidOperationException: Outer failure
             ---> System.ArgumentNullException: Value cannot be null. (Parameter 'x')
               at MyApp.Service.Process(String x) in /src/MyApp/Service.cs:line 42
               --- End of inner exception stack trace ---
               at MyApp.Worker.RunAsync() in /src/MyApp/Worker.cs:line 19
               --- End of stack trace from previous location ---
               at MyApp.Program.Main() in C:\work\MyApp\Program.cs:line 8
            """;

        var entries = StackTraceParser.Parse(trace);

        Assert.Equal(StackTraceEntryKind.ExceptionHeader, entries[0].Kind);
        Assert.Equal("System.InvalidOperationException", entries[0].ExceptionType);
        Assert.False(entries[0].IsInnerException);

        Assert.Equal(StackTraceEntryKind.ExceptionHeader, entries[1].Kind);
        Assert.True(entries[1].IsInnerException);
        Assert.Equal("System.ArgumentNullException", entries[1].ExceptionType);

        var serviceFrame = entries[2];
        Assert.Equal(StackTraceEntryKind.Frame, serviceFrame.Kind);
        Assert.Equal("MyApp.Service.Process(String x)", serviceFrame.Method);
        Assert.Equal("/src/MyApp/Service.cs", serviceFrame.FilePath);
        Assert.Equal(42, serviceFrame.Line);
        Assert.True(serviceFrame.HasSourceLocation);

        var boundary = entries.First(e => e.Kind == StackTraceEntryKind.AsyncBoundary);
        Assert.NotNull(boundary);

        var winFrame = entries[^1];
        Assert.Equal(@"C:\work\MyApp\Program.cs", winFrame.FilePath);
        Assert.Equal(8, winFrame.Line);
    }

    [Fact]
    public void Parse_CzechLocalizedStackTraceFrame()
    {
        var trace = "   v Demo.Calc.Divide(Int32 a, Int32 b) v /tmp/Demo/Calc.cs:řádek 17";
        var entries = StackTraceParser.Parse(trace);

        Assert.Single(entries);
        Assert.Equal(StackTraceEntryKind.Frame, entries[0].Kind);
        Assert.Equal("Demo.Calc.Divide(Int32 a, Int32 b)", entries[0].Method);
        Assert.Equal("/tmp/Demo/Calc.cs", entries[0].FilePath);
        Assert.Equal(17, entries[0].Line);
    }

    [Fact]
    public void Parse_EmptyOrNull_ReturnsEmpty()
    {
        Assert.Empty(StackTraceParser.Parse(null));
        Assert.Empty(StackTraceParser.Parse("   \n  "));
    }
}
