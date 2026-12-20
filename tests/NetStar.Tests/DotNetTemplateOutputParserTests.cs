using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class DotNetTemplateOutputParserTests
{
    private const string SampleListOutput = """
        These templates matched your input:

        Template Name                     Short Name                    Language    Type      Author     Tags
        --------------------------------  ----------------------------  ----------  --------  ---------  -------------------
        API Controller                    apicontroller                 [C#]        item      Microsoft  Web/ASP.NET
        ASP.NET Core Web App (Razor P...  webapp,razor                  [C#]        project   Microsoft  Web/MVC/Razor Pages
        Console App                       console                       [C#],F#,VB  project   Microsoft  Common/Console
        Solution File                     sln,solution                              Solution  Microsoft  Solution
        """;

    private const string SampleHelpOutput = """
        ASP.NET Core Web API (C#)
        Author: Microsoft
        Description: A project template for creating a RESTful Web API using ASP.NET Core controllers or minimal APIs.

        Usage:
          dotnet new webapi [options] [template options]

        Template options:
          -au, --auth <choice>                   The type of authentication to use
                                                 Type: choice
                                                   None           No authentication
                                                   SingleOrg      Organizational
                                                 authentication for a single tenant
                                                 Default: None
          --aad-b2c-instance <aad-b2c-instance>  The Azure Active Directory B2C
                                                 instance to connect to.
                                                 Type: string
                                                 Default:
                                                 https://qualified.domain.name.b2clogin.
                                                 com/
          -ssp, --susi-policy-id                 The sign-in and sign-up policy ID for
          <susi-policy-id>                       this project.
                                                 Type: string
                                                 Default: b2c_1_susi
          -f, --framework <choice>               The target framework for the project.
                                                 Type: choice
                                                   net11.0  Target net11.0
                                                   net10.0  Target net10.0
                                                 Default: net11.0
          --no-restore                           If specified, skips the automatic
                                                 restore of the project on create.
                                                 Type: bool
                                                 Default: false
          --use-program-main                     Whether to generate an explicit
                                                 Program class.
                                                 Type: bool
                                                 Default: false

        To see help for other template languages (F#), use --language option:
           dotnet new webapi -h --language F#
        """;

    [Fact]
    public void ParseTemplateList_FiltersOutItems_AndParsesProjectsAndSolutions()
    {
        var templates = DotNetTemplateOutputParser.ParseTemplateList(SampleListOutput, "test.provider");

        Assert.Equal(3, templates.Count);

        var webapp = Assert.Single(templates, t => t.ShortName == "webapp");
        Assert.Equal("project", webapp.Type);
        Assert.Equal("C#", webapp.Language);
        Assert.Equal(["Web", "MVC", "Razor Pages"], webapp.Tags);

        var console = Assert.Single(templates, t => t.ShortName == "console");
        Assert.Equal("C#", console.Language);
        Assert.Equal(["C#", "F#", "VB"], console.AvailableLanguages);

        var sln = Assert.Single(templates, t => t.ShortName == "sln");
        Assert.True(sln.IsSolution);
        Assert.Null(sln.Language);
        Assert.Equal("Microsoft", sln.Author);
    }

    [Fact]
    public void ParseTemplateHelp_ParsesChoicesBoolsStringsAndWrappedDefaults()
    {
        var baseTemplate = new ProjectTemplateInfo
        {
            ProviderId = "test.provider",
            ShortName = "webapi",
            DisplayName = "ASP.NET Core Web API",
            Type = "project",
            Language = "C#"
        };

        var details = DotNetTemplateOutputParser.ParseTemplateHelp(SampleHelpOutput, baseTemplate);

        Assert.Equal("Microsoft", details.Template.Author);
        Assert.Contains("RESTful Web API", details.Template.Description);
        Assert.Equal(6, details.Options.Count);

        var auth = Assert.Single(details.Options, o => o.Name == "--auth");
        Assert.Equal("-au", auth.ShortName);
        Assert.Equal(ProjectTemplateOptionType.Choice, auth.Type);
        Assert.Equal("None", auth.DefaultValue);
        Assert.Equal(2, auth.Choices.Count);
        Assert.Equal("SingleOrg", auth.Choices[1].Value);

        var b2c = Assert.Single(details.Options, o => o.Name == "--aad-b2c-instance");
        Assert.Equal(ProjectTemplateOptionType.Text, b2c.Type);
        Assert.Equal("https://qualified.domain.name.b2clogin.com/", b2c.DefaultValue);

        var ssp = Assert.Single(details.Options, o => o.Name == "--susi-policy-id");
        Assert.Equal("-ssp", ssp.ShortName);
        Assert.Equal("b2c_1_susi", ssp.DefaultValue);
        Assert.Contains("this project", ssp.Description);

        var fw = Assert.Single(details.Options, o => o.Name == "--framework");
        Assert.Equal(ProjectTemplateOptionType.Choice, fw.Type);
        Assert.Equal("net11.0", fw.DefaultValue);
        Assert.Equal(2, fw.Choices.Count);

        var noRestore = Assert.Single(details.Options, o => o.Name == "--no-restore");
        Assert.Equal(ProjectTemplateOptionType.Bool, noRestore.Type);
        Assert.Equal("false", noRestore.DefaultValue);
    }

    [Fact]
    public void BuildCreateArguments_IncludesNonDefaultOptionsAndEnabledBools()
    {
        var optionDefs = new List<ProjectTemplateOption>
        {
            new()
            {
                Name = "--framework",
                DisplayName = "Framework",
                Type = ProjectTemplateOptionType.Choice,
                DefaultValue = "net11.0"
            },
            new()
            {
                Name = "--no-restore",
                DisplayName = "No restore",
                Type = ProjectTemplateOptionType.Bool,
                DefaultValue = "false"
            },
            new()
            {
                Name = "--use-program-main",
                DisplayName = "Use program main",
                Type = ProjectTemplateOptionType.Bool,
                DefaultValue = "false"
            }
        };

        var request = new ProjectCreationRequest
        {
            ProviderId = "test.provider",
            TemplateShortName = "console",
            Name = "DemoApp",
            OutputDirectory = "/tmp/DemoApp",
            Language = "C#",
            OptionValues = new Dictionary<string, string?>
            {
                ["--framework"] = "net10.0",
                ["--no-restore"] = "false",
                ["--use-program-main"] = "true"
            }
        };

        var args = DotNetTemplateOutputParser.BuildCreateArguments(request, optionDefs);

        Assert.Equal(
            ["new", "console", "-n", "DemoApp", "-o", "/tmp/DemoApp", "-lang", "C#", "--framework", "net10.0", "--use-program-main"],
            args);
    }

    [Fact]
    public void ParseTemplateHelp_ReplacesTruncatedDisplayNameWithFullTitle()
    {
        var baseTemplate = new ProjectTemplateInfo
        {
            ProviderId = "test.provider",
            ShortName = "mvc",
            DisplayName = "ASP.NET Core Web App (Mod...",
            Type = "project",
            Language = "C#"
        };

        var help = """
            ASP.NET Core Web App (Model-View-Controller) (C#)
            Author: Microsoft
            Description: MVC template.
            """;

        var details = DotNetTemplateOutputParser.ParseTemplateHelp(help, baseTemplate);

        Assert.Equal("ASP.NET Core Web App (Model-View-Controller)", details.Template.DisplayName);
    }
}
