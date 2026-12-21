module supplied './SiblingModulesSite.bicep' = {
  name: 'supplied'
  params: {
    flag: true
  }
}

module defaulted './SiblingModulesSite.bicep' = {
  name: 'defaulted'
}
