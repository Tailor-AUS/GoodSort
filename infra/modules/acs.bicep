@description('Globally unique Azure Communication Services resource name.')
param acsName string

@description('Verified email domain resource IDs to link so OTP delivery never hits DomainNotLinked.')
param linkedDomainIds array = []

resource acs 'Microsoft.Communication/communicationServices@2025-09-01' = {
  name: acsName
  location: 'global'
  properties: {
    dataLocation: 'Australia'
    linkedDomains: linkedDomainIds
  }
}

output name string = acs.name
output id string = acs.id
