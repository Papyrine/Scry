# Brindle Claims

Brindle Claims is the claims desk of Brindle Mutual, an insurer that does not exist. It is a whole application built on [Scry](../readme.md): several processes, a schema with migrations, row policies for three audiences, tests at every level, and one command for each way of running it.

The projects under [`/samples`](../docs/sample.md) each show one Scry feature on its own. Brindle shows them at work together, in a domain that needs them: an adjuster, a repair firm and a customer open the same page and are shown different rows, because the server decided so and not the page.

<img src="Brindle.IntegrationTests/Browser/ScreenshotTests.Workboard.verified.png" border="1" alt="The workboard as a claims adjuster: the open claims of one region, soonest promise first, under a search box and filters, with the adjuster's name and role in the top bar">

That picture is a test baseline. Every screenshot in these pages is one, so none of them can go out of date without a test failing first.


## Four ways to run it

Each is one command, run from the repository's root, and each has a page of its own.

| | Command | Needs |
| --- | --- | --- |
| 1. [Tests](docs/scenario-tests.md) | `dotnet test --project showcase/Brindle.Tests` | The .NET SDK in `global.json`, SQL Server LocalDB |
| 2. [Integration tests](docs/scenario-integration-tests.md) | `dotnet test --project showcase/Brindle.IntegrationTests` | The same. Chromium is downloaded by the first run |
| 3. [The whole app, locally](docs/scenario-run-locally.md) | `dotnet run --project showcase/Brindle.AppHost` | The same. No containers |
| 4. [Somewhere cheap in Azure](docs/scenario-azure.md) | The Showcase deploy workflow, or `dotnet aspire deploy`. Running at <https://showcase.webscry.net> | An Azure subscription, and a container runtime to build the images |

The first three need no Docker, no Node and no service beyond LocalDB. [CI](../.github/workflows/showcase.yml) runs the first two on every change to `showcase/` or to the library under it, and [deploys the fourth](../.github/workflows/showcase-deploy.yml) when they pass on `main`.

Brindle is built against the library by project reference, and shares its build output with the repository's other trees. Build or test one tree at a time: two at once break each other.


## What is in the tree

| Project | What it is |
| --- | --- |
| `Brindle.Model` | The contract: the entities, their Scry annotations and the `DbContext`. The only assembly a client is generated from. |
| `Brindle.Database` | The EF Core migrations and the seed. |
| `Brindle.Migrator` | Brings a database up to date, writes the first signing key and seeds an empty database. Runs to completion before anything else starts. |
| `Brindle.Server` | What every host shares: who the caller is, the row policies, how the database is opened and how Scry is set up over it. |
| `Brindle.Api` | The query endpoint, the commands and the sign-in. Stateless, so any number run side by side. |
| `Brindle.Worker` | Does the work that outlasts a request: payments sent to the bank, screening runs, claims moved in bulk. |
| `Brindle.Audit` | The record of what was sent, read back: the disclosure explorer, for the privacy officer. It has no model and answers no query. |
| `Brindle.Gateway` | The one address a browser talks to. Serves the staff app and the customer portal, shares `/api` between the API nodes and passes `/audit` to the audit host. |
| `Brindle.Client` | The generated query types and every named query. The staff app, the operations tool and the tests all ask through it. |
| `Brindle.Web` | The staff app: Blazor WebAssembly. |
| `brindle-portal` | The customer portal: TypeScript, built by Vite, generated from a description of the model. The one part that needs Node. |
| `Brindle.Cli` | `brindle`, the operations tool: exports, live queries and the mailbox from a terminal. |
| `Brindle.AppHost` | The topology, described once for Aspire: scenario 3. |
| `Brindle.Tests` | Scenario 1. |
| `Brindle.IntegrationTests` | Scenario 2. |

[Architecture](docs/architecture.md) says how they fit together and why.


## A claim

Opening a claim from the workboard asks for everything on its page at once: the claim, what may be done to it, its policy, its customer and seven lists, as eleven queries in one request. Opened again with nothing changed, it is a `304`.

<img src="Brindle.IntegrationTests/Browser/ScreenshotTests.Claim.verified.png" border="1" alt="A claim as a supervisor reads it: its figures across the top, then notes, documents, payments and repair work, with the customer, the policy and the other people involved down the side">

A supervisor is sent the fraud score and the note carrying legal advice. The adjuster working the claim is sent neither, the customer reads their own bank account and no note at all, and the firm doing the repair is sent neither what was claimed nor what the policy insures. [Queries](docs/queries.md) covers how the page asks, and [Security](docs/security.md) who is sent what.


## The dashboard

What the desk has open, counted by the database and never by the browser: four aggregates, a database view, three grouped queries, a feed the server holds in memory, and two sources put together as one list. Ten queries, one request, and a `304` when it is come back to with nothing changed.

<img src="Brindle.IntegrationTests/Browser/ScreenshotTests.Dashboard.verified.png" border="1" alt="The dashboard as a supervisor: four figures across the top, open claims by region and by type of loss drawn as bars, payments by stage, four declared catastrophes, and the latest notes and payments">

An adjuster's is their own region's, from the same request. [Queries](docs/queries.md#the-dashboard) takes it a part at a time.


## The Lens

The app explains itself. A toggle in the top bar turns on the Lens, which outlines each part of the screen that Scry answered and names the features behind it. Off, which is how it starts, the page carries no trace of it.

<img src="Brindle.IntegrationTests/Browser/ScreenshotTests.WorkboardWithTheLensOn.verified.png" border="1" alt="The same workboard with the Lens on: the search, the filters and the table of claims are outlined and labelled Typed LINQ, Projection, Functions, Keyset paging, One round trip, Row policies, Masked values, Query filters and Capabilities">

[The Lens](docs/lens.md) covers what it shows and how a page is marked up for it. With it on, **Tour** lists every feature with the pages to see it on, and ticks off what has been on screen; [the feature map](docs/feature-map.md) is the same list as a page.


## Who is who

Signing in is a choice of who to be: eight seeded people, no passwords. It is a demonstration, and [Security](docs/security.md) says what replaces it.

<img src="Brindle.IntegrationTests/Browser/ScreenshotTests.SignIn.verified.png" border="1" alt="The sign-in page: what Scry is and where to read about it, then eight cards, one per persona, each saying what that person does and may see, and a link to the customer portal">

| Sign in as | Who | Reads |
| --- | --- | --- |
| Priya Nair | Claims adjuster, North | The North's claims |
| Marcus Bell | Supervisor | Every region, and notes that carry legal advice |
| Dana Okafor | Fraud analyst | Every region, and notes that carry legal advice |
| Felix Hartmann | Finance | Every region |
| Olive Brandt | Privacy officer | Every region |
| Sam Whitlock | Operations | Every region |
| Tomas Reyes | Reyes Roofing, a repair firm | The claims it was sent work on, and no figure of what was claimed or insured |
| Harriet Lowe | A customer | Her own policies and claims |

Each browser tab can be [a different person](docs/security.md#several-people-in-one-browser), so two of them can have one claim open side by side. The address says who: `/?as=marcus`.

<img src="Brindle.IntegrationTests/Browser/ScreenshotTests.WorkboardAsACustomer.verified.png" border="1" alt="The same page signed in as a customer: it lists her own two claims, under a heading that says so">


## The pages

| Page | Covers |
| --- | --- |
| [Architecture](docs/architecture.md) | The processes, what each may keep, and how a request travels |
| [Tests](docs/scenario-tests.md) | Scenario 1: one process, a real database |
| [Integration tests](docs/scenario-integration-tests.md) | Scenario 2: real processes and a browser |
| [Running locally](docs/scenario-run-locally.md) | Scenario 3: the whole app from one command |
| [In Azure](docs/scenario-azure.md) | Scenario 4: what is deployed, why the queues move to Service Bus, what it costs, the budget that stops it, Cloudflare in front of it, and what the first deployment found |
| [Database](docs/database.md) | Migrations, the migrator, the seed, and moving from LocalDB to SQL Server |
| [Queries](docs/queries.md) | What each screen asks the server, and what the asking costs |
| [Commands](docs/commands.md) | How anything is changed: who may, why not, what a form got wrong, and the month-end freeze |
| [Messaging](docs/messaging.md) | Work carried to a worker by Wolverine, and the mailbox that tells whoever asked |
| [Live queries](docs/live.md) | Pages kept current: what is held open, what carries a change between nodes, and one socket for all of it |
| [The record](docs/audit.md) | Who was sent a customer's data and what they were sent: the disclosure audit, the host that reads it back, and erasure |
| [Agents and the explorer](docs/agents-and-explorer.md) | A program asking on a person's behalf over MCP, and a page for writing a query by hand |
| [The customer portal](docs/portal.md) | A second front end, in TypeScript: generated from a description, live over events, files and forms |
| [The operations tool](docs/cli.md) | A third, in a terminal: a streamed export, a live query over the hub, the mailbox, and a soak |
| [Security](docs/security.md) | Sign-in, signing keys, who reads what, and what a hostile client is refused |
| [Contracts](docs/contracts.md) | What a client may ask, the releases of it kept as files, the gate that replays what their clients send, and ten ways a released contract was changed |
| [Performance](docs/performance.md) | What a page costs as counts a test holds, what is done to keep it low, the benchmarks, and what a first visit downloads |
| [The Lens](docs/lens.md) | The overlay that names the features in use, and the tour of all of them |
| [Feature map](docs/feature-map.md) | Every Scry feature Brindle uses, and where to see it |


## How far it has got

Brindle is being built in stages, and all nine are done: reading, writing, pages kept current, the record of what was sent, the other front ends, a contract changed under its clients, performance, a deployment in Azure, and a tour of the whole. In place are the model and its migrations, the seed, sign-in by persona, row policies over every source, masks over the members only some callers read, the workboard with its search and a list read a page at a time by cursor, an archive that a query filter hides and a capability offers to those who may read it, a claim's page asked for in one request, a dashboard of aggregates, grouped queries, a database view and a feed that is in no table, reference data asked for once and confirmed with a `304` after that, a claim's documents with previews in the list and files fetched only when opened, two API nodes behind a gateway, the Lens with its badges, its panel for a part of a page (the LINQ, the request, and the SQL the server ran for that caller) and its list of everything asked, thirteen commands with their policies, reasons, validators and one transaction each, a month-end freeze that stops all but two of them, a worker that Wolverine carries three of them to over queues in SQL Server, a mailbox that tells whoever sent one how it ended in every window they have open, live queries behind the freeze banner, the workboard, a claim's page and the dashboard, carried between nodes by the database's own change marker and to the browser over one web socket, a record of every answer sent, kept in a database of its own and read back by the privacy officer through an audit host, agents that sign in with a key and ask over MCP as the person they work for, the query explorer for staff, telemetry over OTLP, a customer portal in TypeScript that follows a claim live, takes a new one and hands over its files, an operations tool that exports, watches, lists the mailbox and soaks, a contract at its third release, with the first two kept as files and every request their clients send replayed against the server as it is now, a banner for a client that has been left behind, a budget for each page counted in requests and database commands, answers sent compressed, benchmarks over a database of two hundred thousand claims, a limit on what a first visit downloads, the first three scenarios with their tests, and the fourth deployed to Azure from a description that publishes to Bicep, with a third transport on Service Bus, a workflow that deploys what passed its tests, a smoke test for what it deploys, a budget that stops it and Cloudflare in front of it, and a tour page and a feature map written from the Lens's own catalog.

Not done yet: the Azure scenario has been deployed by a workflow started by hand, and [its page](docs/scenario-azure.md#what-has-not-been-tried) lists what has not been tried there, a run nobody started and a month's bill among them. The benchmarks have been run once, on one machine ([Performance](docs/performance.md#figures)). [Security](docs/security.md#not-in-place-yet) lists what that leaves open today.
