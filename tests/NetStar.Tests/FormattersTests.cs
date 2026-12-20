using NetStar.Plugin.CSharp;
using NetStar.Plugin.Css;
using NetStar.Plugin.Json;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class FormattersTests
{
    [Fact]
    public void JsonFormatter_FormatsValidJson_AndReturnsNullForInvalid()
    {
        var formatted = JsonDocumentFormatter.Format("{\"a\":1,\"b\":[2,3]}", new FormattingOptions(TabSize: 2));
        Assert.NotNull(formatted);
        Assert.Contains("\n  \"a\": 1,", formatted);

        var invalid = JsonDocumentFormatter.Format("{not json", new FormattingOptions());
        Assert.Null(invalid);
    }

    [Fact]
    public void CssFormatter_IndentsRulesAndNormalizesColons()
    {
        var formatted = CssDocumentFormatter.Format(".btn{color:#fff;padding:8px 12px;}", new FormattingOptions(TabSize: 2));
        var expected = """
            .btn {
              color: #fff;
              padding: 8px 12px;
            }
            """.Replace("\r\n", "\n");

        Assert.Equal(expected, formatted);
    }

    [Fact]
    public void CSharpFormatter_NormalizesWhitespaceWithRoslyn()
    {
        var formatted = CSharpDocumentFormatter.Format("class A{void M(){var x=1+2;}}", new FormattingOptions(TabSize: 4));
        Assert.NotNull(formatted);
        Assert.Contains("class A", formatted);
        Assert.Contains("var x = 1 + 2;", formatted);

        var invalid = CSharpDocumentFormatter.Format("class A { void M( {", new FormattingOptions());
        Assert.Null(invalid);
    }

    [Fact]
    public void CSharpFormatter_PreservesBlankLinesBetweenBlocks()
    {
        const string source = """
            using System;

            class Demo
            {
                void A()
                {
                    var x=1;

                    var y=2;
                }

                void B()
                {
                }
            }
            """;

        var formatted = CSharpDocumentFormatter.Format(source, new FormattingOptions(TabSize: 4, InsertSpaces: false));
        Assert.NotNull(formatted);
        Assert.Contains("using System;\n\nclass Demo", formatted);
        Assert.Contains("var x = 1;\n\n\t\tvar y = 2;", formatted);
        Assert.Contains("\t}\n\n\tvoid B()", formatted);
    }

    [Fact]
    public void CSharpFormatter_BreaksChainedCallsLongArgumentsAndInitializers()
    {
        const string source = """
            class Demo
            {
                void Run()
                {
                    var result = builder.DoA().DoB().DoC();
                    Call(firstArg, secondArg, thirdArg, fourthArg);
                    var obj = new Person { Name = "Jan", Age = 30 };
                }
                void Call(int a, int b, int c, int d) {}
            }
            """;

        var formatted = CSharpDocumentFormatter.Format(source, new FormattingOptions(TabSize: 4, InsertSpaces: true));
        Assert.NotNull(formatted);
        Assert.Contains("builder.DoA()\n            .DoB()\n            .DoC();", formatted);
        Assert.Contains("Call(\n            firstArg,\n            secondArg,\n            thirdArg,\n            fourthArg\n        );", formatted);
        Assert.Contains("new Person\n        {\n            Name = \"Jan\",\n            Age = 30\n        };", formatted);
    }

    [Fact]
    public void RazorFormatter_IndentsMarkupAndCodeBlock()
    {
        var raw = """
            @page "/"
            <div>
            <p>Hello</p>
            </div>
            @code {
            private int count = 0;
            }
            """;

        var formatted = RazorDocumentFormatter.Format(raw, new FormattingOptions(TabSize: 2));
        var expected = """
            @page "/"
            <div>
              <p>Hello</p>
            </div>
            @code {
              private int count = 0;
            }
            """.Replace("\r\n", "\n");

        Assert.Equal(expected, formatted);
    }

    [Fact]
    public void RazorFormatter_DoesNotTreatGenericsAsHtmlTagsInsideCodeBlock()
    {
        const string raw = """
            @code {
            protected override void OnInitialized()
            {
            var x = new List<int>();
            var y = Activity.Current;
            }
            }
            """;

        var formatted = RazorDocumentFormatter.Format(raw, new FormattingOptions(TabSize: 4, InsertSpaces: false));
        var expected = """
            @code {
            	protected override void OnInitialized()
            	{
            		var x = new List<int>();
            		var y = Activity.Current;
            	}
            }
            """.Replace("\r\n", "\n");

        Assert.Equal(expected, formatted);
    }
}
