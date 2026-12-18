param kind string = 'v12.0'
param days int = 90

resource server 'Microsoft.Sql/servers@2020-02-02-preview' = {
  name: 'test-server'
  properties: { kind: kind }
}

resource auditing 'Microsoft.Sql/servers/auditingSettings@2020-02-02-preview' = {
  parent: server
  name: 'default'
  properties: {
    isAzureMonitorTargetEnabled: false
    storageEndpoint: resourceGroup().location
    retentionDays: days
  }
}
