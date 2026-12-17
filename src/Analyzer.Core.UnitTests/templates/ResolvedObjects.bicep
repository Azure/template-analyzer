param settings object = { enabled: true }
@allowed([{ enabled: true }])
param withoutDefault object
var settingsAlias = settings

resource fromParameterObject 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'fromParameterObject'
  location: 'eastus'
  properties: settings
}
resource fromVariableObject 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'fromVariableObject'
  location: 'eastus'
  properties: settingsAlias
}
resource fromObjectWithoutDefault 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'fromObjectWithoutDefault'
  location: 'eastus'
  properties: withoutDefault
}
resource literal 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'literal'
  location: 'eastus'
  properties: { enabled: true }
}
