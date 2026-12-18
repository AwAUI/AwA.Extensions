using AwaCSharp;

namespace AwaCSharp.Tests;

// Mirrors the TRX parser / stack frame parts of test "8." in test/csharp-extension.test.mjs; extra expectations were
// produced by running src/testing/trxParser.ts under Node.
public sealed class TrxParserTests
{
    private const string SampleTrx = """
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <TestDefinitions>
            <UnitTest id="id-1" name="Suite.Tests.MathTests.AddsCorrectly">
              <TestMethod className="Suite.Tests.MathTests, Suite.Tests" name="AddsCorrectly" />
            </UnitTest>
            <UnitTest id="id-2" name="Suite.Tests.MathTests.Multiplies">
              <TestMethod className="Suite.Tests.MathTests" name="Multiplies" />
            </UnitTest>
            <UnitTest id="id-3" name="Suite.Tests.Ms.MsSampleTests.ShouldVerifyMsTest">
              <TestMethod className="Suite.Tests.Ms.MsSampleTests" name="ShouldVerifyMsTest" />
            </UnitTest>
          </TestDefinitions>
          <Results>
            <UnitTestResult testId="id-1" testName="AddsCorrectly" outcome="Passed" duration="00:00:00.0150000" />
            <UnitTestResult testId="id-2" testName="Multiplies(3, 4)" outcome="Failed" duration="00:00:00.0420000">
              <Output>
                <ErrorInfo>
                  <Message>Assert.True() Failure: Expected &lt;true&gt;</Message>
                  <StackTrace>   at Suite.Tests.MathTests.Multiplies(Int32 a, Int32 b) in /repo/tests/MathTests.cs:line 18
           at Suite.Tests.Helper.Check() in C:\repo\tests\Helper.cs:line 99</StackTrace>
                </ErrorInfo>
              </Output>
            </UnitTestResult>
            <UnitTestResult testId="id-3" testName="ShouldVerifyMsTest" outcome="NotExecuted" duration="00:00:00.0000000" />
          </Results>
          <ResultSummary outcome="Failed">
            <Counters total="3" executed="2" passed="1" failed="1" />
          </ResultSummary>
        </TestRun>
        """;

    [Fact]
    public void ParsesRealisticTrxWithUnixAndWindowsFrames()
    {
        var trx = TrxParser.ParseTrxXml(SampleTrx);
        Assert.Equal("Failed", trx.Outcome);
        Assert.Equal(3, trx.Total);
        Assert.Equal(2, trx.Executed);
        Assert.Equal(1, trx.Passed);
        Assert.Equal(1, trx.Failed);
        Assert.Equal(1, trx.Skipped);
        Assert.Equal(3, trx.Results.Count);

        var passed = trx.Results[0];
        Assert.Equal("id-1", passed.TestId);
        Assert.Equal("Suite.Tests.MathTests.AddsCorrectly", passed.Fqn);
        Assert.Equal(TestOutcomeState.Passed, passed.Outcome);
        Assert.Equal(15, passed.DurationMs);
        Assert.Null(passed.ErrorMessage);
        Assert.Null(passed.StackTrace);
        Assert.Empty(passed.StackFrames);
        Assert.Null(passed.Stdout);

        var failedCase = Assert.Single(trx.Results, r => r.Outcome == TestOutcomeState.Failed);
        Assert.Equal("Multiplies(3, 4)", failedCase.TestName);
        Assert.Equal("Suite.Tests.MathTests.Multiplies", failedCase.Fqn);
        Assert.Equal(42, failedCase.DurationMs);
        Assert.Equal("Assert.True() Failure: Expected <true>", failedCase.ErrorMessage);
        Assert.Equal(2, failedCase.StackFrames.Count);
        Assert.Equal(new ParsedStackFrame(
            "Suite.Tests.MathTests.Multiplies(Int32 a, Int32 b)",
            "/repo/tests/MathTests.cs",
            18,
            "at Suite.Tests.MathTests.Multiplies(Int32 a, Int32 b) in /repo/tests/MathTests.cs:line 18"), failedCase.StackFrames[0]);
        Assert.Equal("C:\\repo\\tests\\Helper.cs", failedCase.StackFrames[1].FilePath);
        Assert.Equal(99, failedCase.StackFrames[1].Line);

        var skipped = trx.Results[2];
        Assert.Equal(TestOutcomeState.Skipped, skipped.Outcome);
        Assert.Equal("Suite.Tests.Ms.MsSampleTests.ShouldVerifyMsTest", skipped.Fqn);
        Assert.Equal(0, skipped.DurationMs);
    }

    [Fact]
    public void FallsBackToUnitTestNamesTestNamesAndComputedCounters()
    {
        const string xml = """
            <TestRun>
              <TestDefinitions>
                <UnitTest id='a' name='Fallback.Name'><Execution id="e"/></UnitTest>
                <UnitTest id="b" name="Only.UnitTest.Name"><TestMethod className="" name="M" /></UnitTest>
                <UnitTest name="no-id"><TestMethod className="X" name="Y"/></UnitTest>
              </TestDefinitions>
              <Results>
                <UnitTestResult testId="a" testName="T1" outcome="Error" duration="0.00:00:01.5"><Output><StdOut>  hello &amp;amp; &#x41;&#66; &quot;q&quot; &apos;a&apos;
             </StdOut></Output></UnitTestResult>
                <UnitTestResult testId="b" testName="T2" outcome="Timeout" duration="00:00:00.5" />
                <UnitTestResult testId="zz" testName="Ns.Cls.Method(a: 1, b: (2))" outcome="Inconclusive" />
                <UnitTestResult testId="zz2" testName="Ns.Cls.Other(x)
            (y)" outcome="weird" />
                <UnitTestResult testId="c" testName="T4" outcome="Aborted"><Output><ErrorInfo></ErrorInfo></Output></UnitTestResult>
                <UnitTestResult testId="d" testName="T5" outcome="Failed"><Output><ErrorInfo><Message></Message><StackTrace>
               at X() in /a.cs:line 5
            </StackTrace></ErrorInfo></Output></UnitTestResult>
              </Results>
            </TestRun>
            """;
        var trx = TrxParser.ParseTrxXml(xml.ReplaceLineEndings("\n"));
        Assert.Equal("Completed", trx.Outcome);
        Assert.Equal(6, trx.Total);
        Assert.Equal(4, trx.Executed);
        Assert.Equal(0, trx.Passed);
        Assert.Equal(4, trx.Failed);
        Assert.Equal(2, trx.Skipped);

        var r = trx.Results;
        Assert.Equal(["Fallback.Name", "Only.UnitTest.Name", "Ns.Cls.Method", "Ns.Cls.Other(x)\n", "T4", "T5"], r.Select(x => x.Fqn));
        Assert.Equal(["failed", "failed", "skipped", "notRun", "failed", "failed"], r.Select(x => x.Outcome));
        Assert.Equal([1500L, 500L, 0L, 0L, 0L, 0L], r.Select(x => x.DurationMs));
        Assert.Equal("hello &amp; AB \"q\" 'a'", r[0].Stdout);
        Assert.Null(r[4].ErrorMessage);
        Assert.Null(r[4].StackTrace);
        Assert.Equal("", r[5].ErrorMessage);
        Assert.Equal("at X() in /a.cs:line 5", r[5].StackTrace);
        Assert.Equal(new ParsedStackFrame("X()", "/a.cs", 5, "at X() in /a.cs:line 5"), Assert.Single(r[5].StackFrames));
    }

    [Theory]
    [InlineData("00:00:00.0150000", 15)]
    [InlineData("00:00:00.0420000", 42)]
    [InlineData("1.02:03:04.5", 93784500)]
    [InlineData("  00:01:00  ", 60000)]
    [InlineData("00:00:00.0005", 1)]
    [InlineData("00:00:00.00049999999", 0)]
    [InlineData("00:00:01.2345675", 1235)]
    [InlineData("10:5:7", 36307000)]
    [InlineData("bad", 0)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    public void ParseTrxDurationMsMatchesTs(string? duration, long expected) =>
        Assert.Equal(expected, TrxParser.ParseTrxDurationMs(duration));

    [Fact]
    public void ParseStackTraceFramesHandlesJsLineTerminators()
    {
        var frames = TrxParser.ParseStackTraceFrames(
            "at A.B() in /x/y.cs:line 1\r\n   at C.D() in /x/z.cs:line 22  \r\n\r\n   at E.F() in D:\\q.cs:line 3\rat G.H() in /r.cs:line 4\u2028at I.J() in /s.cs:line 5");
        Assert.Equal(
        [
            new ParsedStackFrame("A.B()", "/x/y.cs", 1, "at A.B() in /x/y.cs:line 1"),
            new ParsedStackFrame("C.D()", "/x/z.cs", 22, "at C.D() in /x/z.cs:line 22"),
            new ParsedStackFrame("E.F()", "D:\\q.cs", 3, "at E.F() in D:\\q.cs:line 3"),
            new ParsedStackFrame("G.H()", "/r.cs", 4, "at G.H() in /r.cs:line 4"),
            new ParsedStackFrame("I.J()", "/s.cs", 5, "at I.J() in /s.cs:line 5"),
        ], frames);
    }

    [Fact]
    public void ParseStackTraceFramesSkipsRelativePathsAndFramesWithoutFiles()
    {
        var frames = TrxParser.ParseStackTraceFrames(
            "   at Foo() in relative/path.cs:line 1\n   at Bar() in /abs path/with space.cs:line 7\n   at Baz()\n--- End of stack trace ---");
        Assert.Equal(new ParsedStackFrame("Bar()", "/abs path/with space.cs", 7, "at Bar() in /abs path/with space.cs:line 7"), Assert.Single(frames));
        Assert.Empty(TrxParser.ParseStackTraceFrames(""));
        Assert.Empty(TrxParser.ParseStackTraceFrames(null));
    }

    [Fact]
    public void CountersAttributesUseJsNumberConversion()
    {
        var trx = TrxParser.ParseTrxXml(
            """<TestRun><Results><UnitTestResult testId="x" testName="A" outcome="Passed"/></Results><ResultSummary outcome="Completed"><Counters total=" 0x10 " passed="" failed="2" /></ResultSummary></TestRun>""");
        Assert.Equal(16, trx.Total);
        Assert.Equal(0, trx.Passed);
        Assert.Equal(2, trx.Failed);
        Assert.Equal(2, trx.Executed);
        Assert.Equal(14, trx.Skipped);
    }
}
