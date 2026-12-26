// Two namespaces are left out on purpose, and imported by the files that need them: Scry.Linq and
// Microsoft.EntityFrameworkCore. Each has a ToListAsync and a CountAsync over IQueryable, so a file
// that saw both could call neither. A test asks through Scry or reads the database directly, and
// which one it does is worth being able to see at the top of the file.
global using System.Buffers.Text;
global using System.Net;
global using System.Runtime.CompilerServices;
global using System.Text;
global using System.Text.RegularExpressions;
global using Brindle.Api;
global using Brindle.Client;
global using Brindle.Database;
global using Bunit;
global using EfLocalDb;
global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.TestHost;
global using Microsoft.Extensions.DependencyInjection;
global using Scry;
global using Scry.Generated;
global using TUnit.Assertions.Enums;
global using static VerifyTUnit.Verifier;
