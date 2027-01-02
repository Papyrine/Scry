global using System.Buffers;
global using System.Buffers.Text;
global using System.Collections.Concurrent;
global using System.ComponentModel;
global using System.Diagnostics.CodeAnalysis;
global using System.Globalization;
global using System.IO.Compression;
global using System.Net;
global using System.Reflection;
global using System.Text.Json;
global using System.Text.Json.Serialization;
global using System.Text.Json.Serialization.Metadata;
// [Json] is StringSyntaxAttributeAnalyzer's shortcut attribute. Without the alias it is ambiguous with
// System.Text.Json.Serialization's JsonAttribute, imported above.
global using JsonAttribute = StringSyntaxAttributeAnalyzer.JsonAttribute;
global using Scry;