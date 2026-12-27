// Two namespaces are left out on purpose, and imported by the files that need them: Scry.Linq and
// Microsoft.EntityFrameworkCore. Each has a ToListAsync and a CountAsync over IQueryable, so a file
// that saw both could call neither. A test asks through Scry or reads the database directly, and
// which one it does is worth being able to see at the top of the file.
global using System.Buffers.Text;
global using System.Collections.Concurrent;
global using System.Diagnostics;
global using System.Globalization;
global using System.Linq.Expressions;
global using System.Net;
global using System.Net.Http.Json;
global using System.Reflection;
global using System.Runtime.CompilerServices;
global using System.Security.Cryptography;
global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Text.RegularExpressions;
global using Brindle.Api;
global using Brindle.Cli;
global using Brindle.Client;
global using Brindle.Database;
global using Brindle.Web.Layout;
global using Brindle.Web.Lens;
global using Brindle.Web.Pages;
global using Brindle.Web.Shared;
global using Bunit;
global using EfLocalDb;
global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.Components;
global using Microsoft.AspNetCore.Http;
global using Microsoft.AspNetCore.TestHost;
global using Microsoft.Data.SqlClient;
global using Microsoft.EntityFrameworkCore.Infrastructure;
global using Microsoft.EntityFrameworkCore.Metadata;
global using Microsoft.EntityFrameworkCore.Migrations;
global using Microsoft.Extensions.Configuration;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Hosting;
global using Microsoft.Extensions.Logging;
global using Scry;
global using Scry.Generated;
global using TUnit.Assertions.Enums;
global using Wolverine.Runtime;
global using static VerifyTUnit.Verifier;
