param enabledByDefault bool = true
param disabledByDefault bool = false
param withoutDefault bool
@secure()
param secretFlag string = 'true'

var settings = { enabled: enabledByDefault }
var aliasOfWithoutDefault = withoutDefault

resource fromParameter 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'fromParameter'
  location: 'eastus'
  properties: { enabled: enabledByDefault }
}
resource fromVariable 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'fromVariable'
  location: 'eastus'
  properties: { enabled: settings.enabled }
}
resource fromFunction 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'fromFunction'
  location: 'eastus'
  properties: { enabled: empty(objectKeys({})) }
}
resource passing 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'passing'
  location: 'eastus'
  properties: { enabled: disabledByDefault }
}
resource fromParameterWithoutDefault 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'fromParameterWithoutDefault'
  location: 'eastus'
  properties: { enabled: aliasOfWithoutDefault }
}
resource fromSecureParameter 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'fromSecureParameter'
  location: 'eastus'
  properties: { enabled: bool(secretFlag) }
}
resource fromDeploymentContext 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'fromDeploymentContext'
  location: 'eastus'
  properties: { enabled: resourceGroup().location == 'westus2' }
}
resource literal 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'literal'
  location: 'eastus'
  properties: { enabled: true }
}
resource missingSetting 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'missingSetting'
  location: 'eastus'
  properties: { enabled: false }
}
