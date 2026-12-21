param flag bool = false

resource site 'Microsoft.Web/sites@2022-09-01' = {
  name: 'site'
  location: 'eastus'
  properties: {
    httpsOnly: flag
  }
}
