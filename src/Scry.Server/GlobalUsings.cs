global using System.Buffers;
global using System.Buffers.Binary;
global using System.Buffers.Text;
global using System.ComponentModel;
global using System.Diagnostics;
global using System.Diagnostics.Metrics;
global using System.Globalization;
global using System.Linq.Expressions;
global using System.Runtime.ExceptionServices;
global using System.Security.Cryptography;
global using System.Text.Json;
global using System.Text.Json.Serialization;
global using System.Text.Json.Serialization.Metadata;
global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.Http;
global using Microsoft.AspNetCore.Routing;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.EntityFrameworkCore.Query;
global using Microsoft.Extensions.DependencyInjection;
global using Scry;
global using System.ComponentModel.DataAnnotations;
global using System.Diagnostics.CodeAnalysis;
global using System.Net;
global using System.Threading.Channels;
global using System.Transactions;
global using System.Xml;
global using System.Xml.Linq;
global using Microsoft.AspNetCore.Authentication;
global using Microsoft.AspNetCore.Http.Features;
global using Microsoft.EntityFrameworkCore.Diagnostics;
global using Microsoft.EntityFrameworkCore.Metadata;
global using Microsoft.Extensions.DependencyInjection.Extensions;
global using Microsoft.Extensions.Hosting;
global using Microsoft.Net.Http.Headers;
global using Microsoft.Win32.SafeHandles;
// [Json] is StringSyntaxAttributeAnalyzer's shortcut attribute. Without the alias it is ambiguous with
// System.Text.Json.Serialization's JsonAttribute, imported above.
global using JsonAttribute = StringSyntaxAttributeAnalyzer.JsonAttribute;
// Where each value of one element of a projected collection of rows lies in the object the element
// becomes, as ProjectionPlan.Shape says for a row: one path of names per value, in order.
global using ElementShape = System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<string>>;
