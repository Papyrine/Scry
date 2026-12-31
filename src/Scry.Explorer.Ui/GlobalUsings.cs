global using System.Diagnostics;
global using System.Globalization;
global using System.Net;
global using System.Text;
global using System.Text.Json;
global using BlazorMonaco;
global using BlazorMonaco.Editor;
global using BlazorMonaco.Languages;
global using Microsoft.AspNetCore.Components;
global using Microsoft.AspNetCore.Components.Web;
global using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
global using Microsoft.CodeAnalysis;
global using Microsoft.JSInterop;
global using Scry;
// Supplied by Polyfill in the shipped projects, which this one does not reference. Declared here so
// the project alias CLAUDE.md mandates is available in the explorer too.
global using Cancel = System.Threading.CancellationToken;
global using CancelSource = System.Threading.CancellationTokenSource;
