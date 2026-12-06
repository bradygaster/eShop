# eShop Reference Application - "AdventureWorks"

A reference .NET application implementing an e-commerce website using a services-based architecture with [Aspire](https://aspire.dev/).

![eShop Reference Application architecture diagram](img/eshop_architecture.png)

![eShop homepage screenshot](img/eshop_homepage.png)

## Getting Started

This version of eShop is based on .NET 11.

Previous eShop versions:

* [.NET 8](https://github.com/dotnet/eShop/tree/release/8.0)

### Prerequisites

1. Install a [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) that satisfies [`global.json`](global.json).
2. Install the [Aspire CLI](https://aspire.dev/get-started/install-cli/) and verify that it is available:

    ```console
    aspire --version
    ```

3. Install and start an OCI-compatible container runtime. [Docker Desktop](https://www.docker.com/products/docker-desktop/) is the recommended default. [Podman](https://podman.io/docs/installation) is also supported; follow the [Aspire prerequisites](https://aspire.dev/get-started/prerequisites/) to configure it.
4. Clone the repository:

    ```console
    git clone https://github.com/bradygaster/eShop.git
    cd eShop
    ```

No separate Aspire workload or Visual Studio component is required; the AppHost SDK and hosting integrations are referenced by the projects in this repository.

#### Optional IDE setup

- [Visual Studio](https://visualstudio.microsoft.com/vs/) with the `ASP.NET and web development` workload.
- [Visual Studio Code with C# Dev Kit](https://code.visualstudio.com/docs/csharp/get-started) and the [Aspire extension](https://aspire.dev/get-started/aspire-vscode-extension/).
- The [.NET MAUI workload](https://learn.microsoft.com/dotnet/maui/get-started/installation) if you want to run the client apps.

### Running the solution

> [!WARNING]
> Ensure that your container runtime is running before starting eShop.

#### HTTPS development certificates

The default launch profiles for the AppHost, storefront, and identity service use HTTPS. In an interactive terminal, `aspire run` automatically creates and trusts the HTTPS development certificate; approve any operating-system trust prompt.

Before starting from an IDE or a non-interactive session, you can explicitly create and trust the certificate from an interactive terminal:

```console
aspire certs trust
```

To check that a trusted certificate exists without changing the certificate store:

```console
dotnet dev-certs https --check --trust
```

If your browser still reports certificate errors, see [Aspire's certificate trust guidance](https://aspire.dev/app-host/certificate-configuration/#trusting-the-development-certificate), including the additional OpenSSL and browser prerequisites on Linux.

#### From the terminal

From the repository root, run:

```console
aspire run
```

The root [`aspire.config.json`](aspire.config.json) selects `src/eShop.AppHost/eShop.AppHost.csproj`, avoiding ambiguity with the test AppHosts in the repository. When startup completes, the CLI prints a dashboard URL similar to:

```text
Dashboard: https://localhost:<port>/login?t=<token>
```

Press <kbd>Ctrl</kbd>+<kbd>C</kbd> to stop the AppHost. See the [`aspire run` command](https://aspire.dev/reference/cli/commands/aspire-run/) for additional options.

To run the AppHost in the background instead:

```console
aspire start
aspire ps
```

When you are finished, run `aspire stop`. See the [`aspire start` command](https://aspire.dev/reference/cli/commands/aspire-start/) for details.

> [!NOTE]
> The PostgreSQL (`postgres`) and RabbitMQ (`eventbus`) resources use a [persistent container lifetime](https://aspire.dev/app-host/resource-lifetimes/#persistent-lifetime). Their containers continue running after the AppHost stops and may be reused on the next run. Stop or remove them with your container runtime when they are no longer needed. Persistent lifetime alone does not guarantee durable data: removing or recreating a container can lose its data.

#### From Visual Studio

1. Open `eShop.Web.slnf`.
2. Set `src/eShop.AppHost/eShop.AppHost.csproj` as the startup project.
3. Press <kbd>Ctrl</kbd>+<kbd>F5</kbd> to start eShop and open the Aspire dashboard.

### Using the storefront

In the Aspire dashboard, open the `webapp` endpoint labeled **Online Store**. Select the account icon (**Sign in**) to sign in through Identity.API.

The sample identity database seeds the usernames `alice` and `bob`, both with the password `Pass123$`. These are demonstration accounts, not production credentials. Seeding creates missing accounts but does not reset existing passwords; if you have changed a sample account's password, use the updated password.

#### Simulated payments

Checkout uses a [simulated payment processor](src/PaymentProcessor/IntegrationEvents/EventHandling/OrderStatusChangedToStockConfirmedIntegrationEventHandler.cs), not a real payment gateway. After an order's stock is confirmed, the processor publishes a payment-success or payment-failure event according to `PaymentOptions:PaymentSucceeded`; it does not charge a payment method.

The [default configuration](src/PaymentProcessor/appsettings.json) sets `PaymentSucceeded` to `true`. To exercise the payment-failure path locally, set `PaymentOptions:PaymentSucceeded` to `false` in that file before starting eShop. This setting applies to all payments handled by the processor, not just one order. Restore it to `true` when you are finished.

### .NET MAUI ClientApp

The [.NET MAUI `ClientApp`](src/ClientApp/ClientApp.csproj) starts with mock catalog, basket, ordering, and identity services on its first launch. Its mock data is separate from the running backend. In **Settings**, the **Use Microservices/Containers from eShop** toggle selects real services and exposes configurable endpoint URLs. The service mode and endpoint settings are saved on the device.

### API reference

When eShop is running in the Development environment, open the Aspire dashboard and select the endpoint for `catalog-api`, `ordering-api`, or `webhooks-api`. Each service's root URL redirects to its interactive Scalar API reference, where you can select the available API versions. The reference UI is available only in Development; ordering and webhook API operations require authentication. The reference UI's sign-in is not currently configured for the registered OAuth clients, so it cannot be used to authenticate yet; call those operations with a bearer token obtained another way. This limitation is tracked in [#63](https://github.com/bradygaster/eShop/issues/63).

### Mobile BFF

The `mobile-bff` resource is a [YARP](https://microsoft.github.io/reverse-proxy/) reverse proxy with an external HTTP endpoint, configured in [`ConfigureMobileBffRoutes`](src/eShop.AppHost/Extensions.cs). It forwards three groups of requests:

| Path | Forwarded to |
| --- | --- |
| `/api/catalog/{*any}` and `/catalog-api/api/catalog/...` (the `/catalog-api` prefix is removed) | `catalog-api` |
| `/api/orders/{*any}` | `ordering-api` |
| `/identity/{*any}` (the `/identity` prefix is removed) | `identity-api` |

Catalog and ordering routes match only when the request includes a supported `api-version` query parameter (`1.0`, `1` or, for some catalog routes, `2.0`). Requests that match no route are not forwarded. The proxy does not add authentication; ordering operations still require a bearer token.

### Health checks

Services that call [`MapDefaultEndpoints`](src/eShop.ServiceDefaults/Extensions.cs) expose `/health` and `/alive` only in the Development environment. Use the service's base URL from the Aspire dashboard, not the dashboard URL, to access these paths; for example, append `/health` to the `catalog-api` endpoint.

`/health` runs all registered health checks. `/alive` runs only checks tagged `live`, including the default `self` check, which always returns healthy. Liveness therefore does not establish that the service's dependencies are ready. These routes are not mapped by the shared defaults outside Development.

### Webhooks sample

The `webhooksclient` resource in the Aspire dashboard is a sample receiver for the [Webhooks API](src/Webhooks.API/Apis/WebHooksApi.cs). Sign in to it with the same sample account as the storefront, then use its **Register a new webhook** page (`/add-webhook`) to subscribe to the `OrderPaid` event. The page pre-fills the token from `WebhookClientOptions:Token` in its [`appsettings.json`](src/WebhookClient/appsettings.json) and registers the client's `/check` (grant) and `/webhook-received` (delivery) URLs. When a later order is paid, the Webhooks API posts the event to the client and it appears on the client's home page.

The Webhooks API also defines `CatalogItemPriceChange` and `OrderShipped` event types, but the sample page only registers `OrderPaid`. Received hooks are kept in memory by the client.

### Running tests

Run the server tests:

```powershell
dotnet test --solution eShop.Web.slnf
```

The Playwright browser journeys require [Node.js 20 or later](https://nodejs.org/) with npm and the seeded `bob` account. For a fresh sample database, set the following environment variables in your shell:

In Bash:

```bash
export ESHOP_USE_HTTP_ENDPOINTS=1
export USERNAME1=bob
export PASSWORD='Pass123$'
```

In PowerShell:

```powershell
$env:ESHOP_USE_HTTP_ENDPOINTS = '1'
$env:USERNAME1 = 'bob'
$env:PASSWORD = 'Pass123$'
```

These are sample credentials. If you have changed the seeded account's password, use the updated password instead. The HTTP setting matches the browser test configuration used in CI.

Ensure your container runtime is running, then install the browser-test dependencies and Chromium:

```console
npm ci
npx playwright install chromium
```

On a supported Linux distribution, Chromium may also need system libraries. Before running the tests, install them with `npx playwright install-deps chromium`, or replace the Chromium install command above with `npx playwright install --with-deps chromium`. Installing system dependencies can require administrator privileges. See [Playwright's system dependency instructions](https://playwright.dev/docs/browsers#install-system-dependencies).

Run the browser tests:

```console
npm run test:e2e
```

Playwright starts the AppHost if no server is already available at `http://localhost:5045`. If you reuse an existing eShop instance, start it with `ESHOP_USE_HTTP_ENDPOINTS=1`.

> [!WARNING]
> The tests remove the signed-in user's cart items and place an order. Run them only against an isolated, disposable eShop instance with a test account and test data, never against an instance whose data you need to keep.

### Optional: AI Chatbot with Microsoft Foundry

This option provisions a Microsoft Foundry resource during local development, so first authenticate to Azure and configure the subscription and location:

```powershell
az login
aspire secret set "Azure:SubscriptionId" "<subscription-id>"
aspire secret set "Azure:Location" "eastus"
```

Then enable Foundry and start eShop:

```powershell
$env:UseFoundry = "true"
aspire run
```

Aspire provisions the `gpt-4.1-mini` and `text-embedding-3-small` deployments and injects their connection information into the consuming projects. The storefront's chat model powers the shopping assistant (the floating **Ask the assistant** button): it can search the catalog, show or add to the signed-in user's cart, and read the user's profile claims. The embedding model enables semantic catalog search.

Without `UseFoundry=true`, the assistant panel shows "Assistant isn't switched on" and catalog search falls back to name matching. The AppHost also contains an Ollama option, but it is switched off by a hard-coded `useOllama = false` in [`AppHost.cs`](src/eShop.AppHost/AppHost.cs) and is not configurable from the command line. Embeddings are generated only when catalog items are seeded or saved, and seeding runs only on an empty catalog (see [Sample data](#sample-data)). Enable Foundry before the first run, or reset the catalog database, to get embeddings for the sample items; items without an embedding are excluded from semantic search results. The Foundry hosting integration currently uses a preview package. See [local Azure provisioning](https://aspire.dev/integrations/cloud/azure/local-provisioning/) and the [Microsoft Foundry hosting integration](https://aspire.dev/integrations/cloud/azure/azure-ai-foundry/azure-ai-foundry-host/) for details.

### Deploy to Azure Container Apps

The AppHost is already configured with an Azure Container Apps environment, so the Aspire CLI can deploy directly from the application model. See the [Aspire Azure Container Apps deployment guide](https://aspire.dev/deployment/azure/container-apps/) for details.

> [!WARNING]
> This sample deploys PostgreSQL, Redis, and RabbitMQ as containers in Azure Container Apps. This configuration is intended for evaluation and demonstrations, not production data.

Prerequisites:

- The prerequisites listed above, including a running container runtime.
- The [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli), an active Azure subscription, and permission to create resources.

Sign in, optionally preview the deployment pipeline, and deploy:

```console
az login
aspire deploy --list-steps
aspire deploy
```

For local interactive use, `aspire deploy` prompts for missing Azure settings. For non-interactive use, provide them explicitly:

```powershell
$env:Azure__SubscriptionId = "<subscription-id>"
$env:Azure__Location = "eastus"
$env:Azure__ResourceGroup = "rg-eshop-demo"
aspire deploy --non-interactive
```

Use [`aspire publish`](https://aspire.dev/reference/cli/commands/aspire-publish/) when you need deployment artifacts for inspection or another deployment tool. Running it first is not required: `aspire deploy` invokes the deployment pipeline and its dependencies directly rather than consuming an earlier publish output.

When you no longer need the deployment, run [`aspire destroy`](https://aspire.dev/reference/cli/commands/aspire-destroy/). This deletes the entire configured resource group, including resources that Aspire did not create, so review the target carefully before confirming.

## Contributing

For more information on contributing to this repo, read [the contribution documentation](./CONTRIBUTING.md) and [the Code of Conduct](CODE-OF-CONDUCT.md).

### Sample data

The sample catalog data is defined in [catalog.json](src/Catalog.API/Setup/catalog.json). Those product names, descriptions, and brand names are fictional and were generated using [GPT-35-Turbo](https://learn.microsoft.com/en-us/azure/ai-services/openai/how-to/chatgpt), and the corresponding [product images](src/Catalog.API/Pics) were generated using [DALL·E 3](https://openai.com/dall-e-3).

At startup, the [catalog seeder](src/Catalog.API/Infrastructure/CatalogContextSeed.cs) imports this file only if the catalog items table is empty. Editing `catalog.json` and restarting eShop does not update an existing catalog; the file is seed data, not live configuration.

## eShop on Azure

For a version of this app configured for deployment on Azure, please view [the eShop on Azure](https://github.com/Azure-Samples/eShopOnAzure) repo.
