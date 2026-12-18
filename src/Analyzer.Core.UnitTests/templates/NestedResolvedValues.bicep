param enabledByDefault bool = true

module widgets './NestedResolvedValuesModule.bicep' = {
  name: 'widgets'
  params: {
    enabled: enabledByDefault
  }
}
