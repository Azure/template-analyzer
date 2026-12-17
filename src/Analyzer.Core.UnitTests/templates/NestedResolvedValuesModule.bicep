param enabled bool

resource fromModuleParameter 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'fromModuleParameter'
  location: 'eastus'
  properties: { enabled: enabled }
}
resource literal 'Contoso.ScannerTests/widgets@2021-04-01' = {
  name: 'literal'
  location: 'eastus'
  properties: { enabled: true }
}
