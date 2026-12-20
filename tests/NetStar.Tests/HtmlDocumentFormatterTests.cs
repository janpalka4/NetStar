using NetStar.Plugin.Html;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class HtmlDocumentFormatterTests
{
    [Fact]
    public void Format_IndentsNestedHtmlAndHandlesVoidElements()
    {
        var raw = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Demo</title></head><body><div class=\"card\"><h1>Hello</h1><p>World</p><br></div></body></html>";
        var formatted = HtmlDocumentFormatter.Format(raw, new FormattingOptions(TabSize: 2, InsertSpaces: true));

        var expected = """
            <!DOCTYPE html>
            <html>
              <head>
                <meta charset="utf-8">
                <title>Demo</title>
              </head>
              <body>
                <div class="card">
                  <h1>Hello</h1>
                  <p>World</p>
                  <br>
                </div>
              </body>
            </html>
            """.Replace("\r\n", "\n");

        Assert.Equal(expected, formatted);
    }

    [Fact]
    public void Format_FormatsEmbeddedStyleBlock()
    {
        var raw = "<style>.card{color:#fff;padding:8px;}</style>";
        var formatted = HtmlDocumentFormatter.Format(raw, new FormattingOptions(TabSize: 2, InsertSpaces: true));

        var expected = """
            <style>
              .card {
                color:#fff;
                padding:8px;
              }
            </style>
            """.Replace("\r\n", "\n");

        Assert.Equal(expected, formatted);
    }
}
