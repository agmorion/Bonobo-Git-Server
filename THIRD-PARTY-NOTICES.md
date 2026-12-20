Third-party components
======================

Bonobo Git Server itself is published under the MIT license (see [license.md](license.md)).  It includes the components below, each under its own license; the license texts are at the links given, and many are also inside the packages.  Version numbers are those of this release.

## Bundled git

| Component | Version | License |
|---|---|---|
| [MinGit](https://github.com/git-for-windows/git) (Git for Windows for applications), in `App_Data\Git` | 2.56.1 | [GPL-2.0](https://github.com/git-for-windows/git/blob/main/COPYING), with components under their own licenses (`App_Data\Git\LICENSE.txt` has git's license; the components' license texts are in `App_Data\Git\usr\share\licenses` and `App_Data\Git\ucrt64\share\licenses`) |
| MinGit for Windows 7, 8 and 8.1 (the last Git for Windows that runs there; used only on those versions), in `App_Data\Git-Windows7` | 2.46.2 | The same (`App_Data\Git-Windows7\LICENSE.txt`; the components' license texts are in `App_Data\Git-Windows7\usr\share\licenses` and `App_Data\Git-Windows7\mingw64\share\licenses`) |

Git is free software under the GNU General Public License version 2.  Bonobo runs it unmodified as a separate program.  Its complete source code is available from the Git for Windows project at <https://github.com/git-for-windows/git/releases>, under the tags of the versions above.

## Server components

| Component | Version | License |
|---|---|---|
| [AngleSharp](https://anglesharp.github.io/) (AngleSharp, AngleSharp.Css) | 1.10.0, 1.4.0 | [MIT](https://licenses.nuget.org/MIT) |
| [AnonymousComparer](http://linqcomparer.codeplex.com/) | 1.3.0.0 | See the [project's license](http://linqcomparer.codeplex.com/license) |
| [Antlr](https://github.com/antlr/antlrcs) (Antlr, the Antlr3 runtime) | 3.5.0.2 | [BSD-3-Clause](http://www.antlr3.org/license.html) |
| [CommonServiceLocator](https://github.com/unitycontainer/commonservicelocator) | 1.3 | [Ms-PL](http://commonservicelocator.codeplex.com/license) |
| [Entity Framework](https://github.com/dotnet/ef6) (EntityFramework) | 6.1.3 | [Microsoft .NET Library License](http://go.microsoft.com/fwlink/?LinkID=320539) |
| [HtmlSanitizer](https://github.com/mganss/HtmlSanitizer) | 11.0.26 | [MIT](https://licenses.nuget.org/MIT) |
| [LibGit2Sharp](https://github.com/libgit2/libgit2sharp/) | 0.23.1 | [MIT](https://github.com/libgit2/libgit2sharp/raw/master/LICENSE.md) |
| [libgit2](https://github.com/libgit2/libgit2) (LibGit2Sharp.NativeBinaries) | 1.0.164 | [GPL-2.0 with the linking exception](https://raw.githubusercontent.com/libgit2/libgit2/master/COPYING) |
| [Markdig](https://github.com/xoofx/markdig) | 1.6.0 | [BSD-2-Clause](https://licenses.nuget.org/BSD-2-Clause) |
| [MediaTypeMap](https://github.com/samuelneff/MimeTypeMap) | 2.1.0.0 | [MIT](https://github.com/samuelneff/MimeTypeMap/blob/master/LICENSE) |
| [ASP.NET MVC](https://github.com/aspnet/AspNetWebStack) (Microsoft.AspNet.Mvc, Microsoft.AspNet.Razor, Microsoft.AspNet.WebPages) | 5.2.7, 3.2.7, 3.2.7 | [Microsoft .NET Library License](http://www.microsoft.com/web/webpi/eula/net_library_eula_ENU.htm) |
| Microsoft.AspNet.Web.Optimization | 1.1.3 | [Microsoft ASP.NET component license](http://www.microsoft.com/web/webpi/eula/aspnetcomponent_rtw_enu.htm) |
| Microsoft.CodeDom.Providers.DotNetCompilerPlatform (compiles the pages, in `bin\roslyn`) | 1.0.5 | [Microsoft .NET Library License](http://www.microsoft.com/web/webpi/eula/net_library_eula_ENU.htm) |
| Microsoft.Net.Compilers (used to build Bonobo; not installed) | 2.2.0 | [Microsoft license](http://go.microsoft.com/fwlink/?LinkId=529444) |
| Microsoft.Web.Infrastructure | 1.0.0.0 | Microsoft .NET Library License |
| [Microsoft Identity Model](https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet) (Microsoft.IdentityModel.JsonWebTokens, Microsoft.IdentityModel.Logging, Microsoft.IdentityModel.Protocols, Microsoft.IdentityModel.Protocols.WsFederation, Microsoft.IdentityModel.Tokens, Microsoft.IdentityModel.Tokens.Saml, Microsoft.IdentityModel.Xml, System.IdentityModel.Tokens.Jwt) | 5.7.0 | [MIT](https://licenses.nuget.org/MIT) |
| [Katana](https://github.com/aspnet/AspNetKatana) (Microsoft.Owin, Microsoft.Owin.Host.SystemWeb, Microsoft.Owin.Security, Microsoft.Owin.Security.Cookies, Microsoft.Owin.Security.WsFederation) | 4.2.3 | [Apache-2.0](https://licenses.nuget.org/Apache-2.0) |
| [MvcCheckBoxList](https://www.nuget.org/packages/MvcCheckBoxList) | 1.4.5 | [CPOL 1.02](http://www.codeproject.com/info/cpol10.aspx) |
| [Newtonsoft.Json](https://www.newtonsoft.com/json) | 13.0.4 | [MIT](https://licenses.nuget.org/MIT) |
| [Owin](https://github.com/owin-contrib/owin-hosting/) | 1.0 | [Apache-2.0](https://github.com/owin-contrib/owin-hosting/blob/master/LICENSE.txt) |
| [Serilog](https://serilog.net/) (Serilog, Serilog.Settings.AppSettings, Serilog.Sinks.File, Serilog.Sinks.RollingFile) | 2.4.0, 2.1.0, 3.2.0, 3.3.0 | [Apache-2.0](http://www.apache.org/licenses/LICENSE-2.0) |
| [System.Data.SQLite](https://system.data.sqlite.org/) (System.Data.SQLite, System.Data.SQLite.Core, System.Data.SQLite.EF6, System.Data.SQLite.Linq) and [SQLite](https://www.sqlite.org/) | 1.0.104.0 | [Public domain](https://www.sqlite.org/copyright.html) |
| .NET libraries (System.Buffers, System.Collections.Immutable, System.Memory, System.Numerics.Vectors, System.Runtime.CompilerServices.Unsafe, System.Text.Encoding.CodePages, System.Threading.Tasks.Extensions, System.ValueTuple) | 4.6.1, 10.0.14, 4.6.3, 4.6.1, 6.1.2, 8.0.0, 4.5.4, 4.6.2 | [MIT](https://licenses.nuget.org/MIT) |
| [UDE.CSharp](https://www.nuget.org/packages/UDE.CSharp) (a port of Mozilla's character set detector) | 1.1.0 | MPL-1.1 / GPL-2.0 / LGPL-2.1, at your choice |
| [Unity](https://github.com/unitycontainer/unity) (Unity, Unity.Abstractions, Unity.Container, Unity.Mvc) | 5.11.7, 5.11.1, 5.11.1, 5.11.1 | [Apache-2.0](https://github.com/unitycontainer/unity/blob/v5.x/LICENSE) |
| [WebActivatorEx](https://github.com/davidebbo/WebActivator) | 2.2.0 | [Apache-2.0](http://opensource.org/licenses/Apache-2.0) |
| WebGrease | 1.6.0 | [Microsoft ASP.NET component license](http://www.microsoft.com/web/webpi/eula/aspnetcomponent_rtw_ENU.htm) |
| [YamlDotNet](https://github.com/aaubry/YamlDotNet) | 18.1.0 | [MIT](https://licenses.nuget.org/MIT) |

## Scripts, styles and fonts in the pages

| Component | Version | License |
|---|---|---|
| [jQuery](https://jquery.com/) | 1.12.4 | [MIT](https://jquery.org/license) |
| [jQuery UI](https://jqueryui.com/) | 1.8.7 | MIT (as distributed by Microsoft with ASP.NET MVC 3, under that product's license) |
| [jQuery Validation Plugin](https://jqueryvalidation.org/) | 1.15.0 | MIT |
| jQuery Unobtrusive Validation, MicrosoftAjax, MicrosoftMvcAjax, MicrosoftMvcValidation | | Microsoft (license in each file's header) |
| [clipboard.js](https://clipboardjs.com/) | 1.5.8 | MIT |
| [highlight.js](https://highlightjs.org/) | 9.1.0 | [BSD-3-Clause](https://git.io/hljslicense) |
| [Pure](https://purecss.io/) | 0.4.2 | BSD (Yahoo! Inc.) |
| [Font Awesome](https://fontawesome.com/v4/) | 4.3.0 | Font: SIL OFL 1.1; CSS: MIT |
| [Open Sans](https://fonts.google.com/specimen/Open+Sans) | | Apache-2.0 |
