global using System.Buffers;
global using System.Diagnostics.Metrics;
global using System.Globalization;
global using System.Text.Json;
global using System.Text.Json.Serialization;
global using System.Text.Json.Serialization.Metadata;
global using System.Text.RegularExpressions;
global using System.Threading.Tasks;
global using Microsoft.Extensions.DependencyInjection;
global using Scry;
global using Scry.Linq;
global using static VerifyTUnit.Verifier;
global using System.Buffers.Text;
global using System.Diagnostics.CodeAnalysis;
global using System.Linq.Expressions;
global using System.Net;
global using System.Reflection.Emit;
global using System.Security.Cryptography;
global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.Http;
global using Microsoft.AspNetCore.TestHost;
global using Microsoft.Extensions.Logging;
global using TUnit.Assertions.Enums;
// [Json] is StringSyntaxAttributeAnalyzer's shortcut attribute. Without the alias it is ambiguous with
// System.Text.Json.Serialization's JsonAttribute, imported above.
global using JsonAttribute = StringSyntaxAttributeAnalyzer.JsonAttribute;
