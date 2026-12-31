# What stands between Brindle's gateway and the internet when the deployment has a name of its
# own: the records in Cloudflare that claim the name for Azure and point it at the gateway, and the
# certificate Azure answers Cloudflare with. The deployment workflow runs one step of this at a
# time, around the deployment itself. showcase/docs/scenario-azure.md says why each is there.
#
#   ./showcase/deploy/edge.ps1 -Step Claim         before deploying: the record that proves the name is ours
#   ./showcase/deploy/edge.ps1 -Step Certificate   the certificate's name, if the environment holds one
#   ./showcase/deploy/edge.ps1 -Step Certificate -Make   and makes one where it holds none
#   ./showcase/deploy/edge.ps1 -Step Point         after deploying: the name, pointed at the gateway
#   ./showcase/deploy/edge.ps1 -Step Ranges        whether Cloudflare's addresses are still the ones allowed in
#
# It needs the Azure CLI signed in, and for every step but the last a Cloudflare API token in
# CLOUDFLARE_API_TOKEN that may edit the zone's DNS records and its certificates, with the zone's
# id in CLOUDFLARE_ZONE_ID.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Claim', 'Certificate', 'Point', 'Ranges')]
    [string] $Step,

    # The name the deployment answers to, such as showcase.example.com.
    [string] $Domain = $env:BRINDLE_DOMAIN,

    # The deployment's resource group.
    [string] $Group = $env:GROUP,

    # With Certificate: make and upload one where the environment has none.
    [switch] $Make
)

$ErrorActionPreference = 'Stop'

# What the certificate is called in the environment. The gateway's custom domain names it.
$certificate = 'cloudflare-origin'

function Invoke-Cloudflare([string] $Method, [string] $Path, $Body) {
    if (-not $env:CLOUDFLARE_API_TOKEN) {
        throw 'CLOUDFLARE_API_TOKEN is not set'
    }

    $request = @{
        Method = $Method
        Uri = "https://api.cloudflare.com/client/v4$Path"
        Headers = @{ Authorization = "Bearer $env:CLOUDFLARE_API_TOKEN" }
    }
    if ($null -ne $Body) {
        $request.Body = $Body | ConvertTo-Json -Depth 5
        $request.ContentType = 'application/json'
    }

    $answer = Invoke-RestMethod @request
    if (-not $answer.success) {
        throw "Cloudflare refused $Method ${Path}: $($answer.errors | ConvertTo-Json -Compress)"
    }

    $answer.result
}

# Makes a record say what it should, whether or not it was there before. Proxied is what puts
# Cloudflare in front of an address: a record that is not is only a name for it.
function Set-Record([string] $Type, [string] $Name, [string] $Content, [bool] $Proxied) {
    if (-not $env:CLOUDFLARE_ZONE_ID) {
        throw 'CLOUDFLARE_ZONE_ID is not set'
    }

    $records = "/zones/$env:CLOUDFLARE_ZONE_ID/dns_records"
    $wanted = @{
        type = $Type
        name = $Name
        content = $Content
        proxied = $Proxied

        # One means Cloudflare's own choice, which is the only one a proxied record may have.
        ttl = 1
    }

    $found = @(Invoke-Cloudflare Get "${records}?type=$Type&name=$Name")
    if ($found.Count -eq 0) {
        Invoke-Cloudflare Post $records $wanted | Out-Null
        "Made $Type $Name"
        return
    }

    if ($found[0].content.Trim('"') -eq $Content -and $found[0].proxied -eq $Proxied) {
        "$Type $Name is as it should be"
        return
    }

    Invoke-Cloudflare Put "$records/$($found[0].id)" $wanted | Out-Null
    "Changed $Type $Name"
}

function Invoke-Azure {
    $answer = az @args
    if ($LASTEXITCODE -ne 0) {
        throw "az $($args -join ' ') failed"
    }

    $answer
}

function Assert-Named {
    if (-not $Domain) {
        throw 'No name to work on: pass -Domain or set BRINDLE_DOMAIN'
    }
}

function Assert-Grouped {
    if (-not $Group) {
        throw 'No resource group to work on: pass -Group or set GROUP'
    }
}

switch ($Step) {
    # Azure binds a name to an app only for a subscription the name's owner has named, in a record
    # beside it. The value is the subscription's own, so it can be written before anything exists.
    'Claim' {
        Assert-Named
        $subscription = Invoke-Azure account show --query id --output tsv
        $proof = Invoke-Azure rest --method post --url "https://management.azure.com/subscriptions/$subscription/providers/Microsoft.App/getCustomDomainVerificationId?api-version=2025-01-01" --output tsv
        Set-Record TXT "asuid.$Domain" $proof $false
    }

    # The certificate is Cloudflare's own Origin CA's, which only Cloudflare trusts and which is all
    # that has to. Its key is made here, used to ask for the certificate, uploaded with it and
    # deleted: it is kept nowhere but in Azure. Fifteen years, the longest there is, since nothing
    # renews it.
    'Certificate' {
        Assert-Named
        Assert-Grouped
        $environment = Invoke-Azure containerapp env list --resource-group $Group --query '[0].name' --output tsv
        $held = $false
        if ($environment) {
            $names = @(Invoke-Azure containerapp env certificate list --resource-group $Group --name $environment --query '[].name' --output tsv)
            $held = $names -contains $certificate
        }

        if (-not $held -and $Make) {
            if (-not $environment) {
                throw "No container app environment in $Group to hold a certificate"
            }

            $work = Join-Path ([IO.Path]::GetTempPath()) "brindle-origin-$([Guid]::NewGuid().ToString('n'))"
            New-Item -ItemType Directory $work | Out-Null
            try {
                openssl req -new -newkey rsa:2048 -nodes -keyout "$work/key.pem" -out "$work/request.pem" -subj "/CN=$Domain" 2>$null
                if ($LASTEXITCODE -ne 0) {
                    throw 'openssl could not make a key and a request'
                }

                $signed = Invoke-Cloudflare Post '/certificates' @{
                    csr = Get-Content "$work/request.pem" -Raw
                    hostnames = @($Domain)
                    request_type = 'origin-rsa'
                    requested_validity = 5475
                }

                $both = $signed.certificate.TrimEnd() + "`n" + (Get-Content "$work/key.pem" -Raw)
                Set-Content "$work/origin.pem" -Value $both -NoNewline
                Invoke-Azure containerapp env certificate upload --resource-group $Group --name $environment --certificate-file "$work/origin.pem" --certificate-name $certificate --output none
                $held = $true
                "Made a certificate for $Domain and uploaded it as $certificate"
            }
            finally {
                Remove-Item $work -Recurse -Force
            }
        }

        $name = $held ? $certificate : ''
        "The environment holds: $($held ? $certificate : 'no certificate')"
        if ($env:GITHUB_OUTPUT) {
            "name=$name" >> $env:GITHUB_OUTPUT
        }
    }

    # The gateway's own address is the environment's, and changes if the group is deleted and made
    # again. So the name is pointed at it after every deployment.
    'Point' {
        Assert-Named
        Assert-Grouped
        $address = Invoke-Azure containerapp show --name gateway --resource-group $Group --query properties.configuration.ingress.fqdn --output tsv
        Set-Record CNAME $Domain $address $true
    }

    # The gateway lets in Cloudflare's addresses and no others, and the list of them is written
    # into the deployment. Cloudflare changes it rarely and says so in public. A warning and not a
    # failure: a range Cloudflare has added is a few visitors turned away, and not a reason to
    # leave the deployment as it was.
    'Ranges' {
        $source = Join-Path $PSScriptRoot '../Brindle.AppHost/Deployment.cs'
        $allowed = [regex]::Matches((Get-Content $source -Raw), '"(\d+\.\d+\.\d+\.\d+/\d+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object
        $published = (Invoke-RestMethod 'https://www.cloudflare.com/ips-v4') -split '\s+' | Where-Object { $_ } | Sort-Object
        $apart = Compare-Object $allowed $published
        if ($apart) {
            $missing = ($apart | Where-Object SideIndicator -eq '=>').InputObject -join ', '
            $stale = ($apart | Where-Object SideIndicator -eq '<=').InputObject -join ', '
            "::warning file=showcase/Brindle.AppHost/Deployment.cs::Cloudflare's addresses have changed. Not yet allowed in: [$missing]. Allowed in and no longer Cloudflare's: [$stale]."
        }
        else {
            "The $($allowed.Count) ranges allowed in are the ones Cloudflare publishes"
        }
    }
}
