@secure()
type ProtectedText = string

type Config = {
  @secure()
  direct: string
  aliased: ProtectedText
  ordinary: string
}

param input Config

resource direct 'Microsoft.Web/sites@2021-03-01' = {
  name: 'direct'
  kind: 'api'
  location: 'eastus'
  properties: { httpsOnly: bool(input.direct) }
}

resource aliased 'Microsoft.Web/sites@2021-03-01' = {
  name: 'aliased'
  kind: 'api'
  location: 'eastus'
  properties: { httpsOnly: bool(input.aliased) }
}

resource ordinary 'Microsoft.Web/sites@2021-03-01' = {
  name: 'ordinary'
  kind: 'api'
  location: 'eastus'
  properties: { httpsOnly: bool(input.ordinary) }
}
