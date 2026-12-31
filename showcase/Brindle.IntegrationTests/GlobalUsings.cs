// Scry.Linq is imported and Microsoft.EntityFrameworkCore is not: both have a ToListAsync and a
// CountAsync over IQueryable. These tests ask through Scry, as a client does. The few that read the
// database itself do it with a SqlConnection.
global using System.Collections.Concurrent;
global using System.Diagnostics;
global using System.Globalization;
global using System.Net;
global using System.Net.Sockets;
global using System.Runtime.CompilerServices;
global using System.Security.Cryptography;
global using System.Text;
global using System.Text.Json;
global using System.Text.RegularExpressions;
global using Brindle.Client;
global using Brindle.Database;
global using EfLocalDb;
global using Microsoft.AspNetCore.Http.Connections;
global using Microsoft.AspNetCore.SignalR.Client;
global using Microsoft.Data.SqlClient;
global using Microsoft.Playwright;
global using ModelContextProtocol.Client;
global using ModelContextProtocol.Protocol;
global using Scry;
global using Scry.Generated;
global using Scry.Linq;
global using TUnit.Assertions.Enums;
global using TUnit.Core.Interfaces;
global using static VerifyTUnit.Verifier;
