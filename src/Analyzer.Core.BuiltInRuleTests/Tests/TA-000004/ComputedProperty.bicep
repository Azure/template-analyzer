@allowed([
  'clientCertEnabled'
  'httpsOnly'
])
param input string

resource app 'Microsoft.Web/sites@2021-03-01' = {
  name: 'app'
  kind: 'api'
  location: 'eastus'
  properties: { '${input}': true }
}
