@description('Azure region for the Static Web App control plane (static assets are served via global CDN POPs).')
param location string

@description('Globally unique Azure Static Web App name.')
param swaName string

@description('Bind thegoodsort.org and www.thegoodsort.org custom domains when ready for DNS cutover.')
param bindCustomDomains bool = false

resource swa 'Microsoft.Web/staticSites@2025-03-01' = {
  name: swaName
  location: location
  sku: {
    name: 'Free'
    tier: 'Free'
  }
  properties: {}
}

resource apexDomain 'Microsoft.Web/staticSites/customDomains@2025-03-01' = if (bindCustomDomains) {
  parent: swa
  name: 'thegoodsort.org'
  properties: {}
}

resource wwwDomain 'Microsoft.Web/staticSites/customDomains@2025-03-01' = if (bindCustomDomains) {
  parent: swa
  name: 'www.thegoodsort.org'
  properties: {}
}

output name string = swa.name
output defaultHostname string = swa.properties.defaultHostname
