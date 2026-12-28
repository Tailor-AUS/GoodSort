@description('Azure region for the scheduled query alert rule.')
param location string

@description('Email address receiving operational alerts.')
param opsAlertEmail string

@description('Resource ID of the Container App monitored by metric alerts.')
param containerAppId string

@description('Resource ID of the Log Analytics workspace queried for OTP email errors.')
param logAnalyticsWorkspaceId string

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: 'goodsort-email'
  location: 'global'
  properties: {
    groupShortName: 'gsEmail'
    enabled: true
    emailReceivers: [
      {
        name: 'ops'
        emailAddress: opsAlertEmail
        useCommonAlertSchema: true
      }
    ]
  }
}

resource apiDownAlert 'Microsoft.Insights/metricAlerts@2026-01-01' = {
  name: 'gs-api-down'
  location: 'global'
  properties: {
    description: 'Fires when the GoodSort API has fewer than 1 running replica for 5 minutes.'
    severity: 1
    enabled: true
    scopes: [
      containerAppId
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT5M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          criterionType: 'StaticThresholdCriterion'
          name: 'cond0'
          metricName: 'Replicas'
          operator: 'LessThan'
          threshold: 1
          timeAggregation: 'Average'
        }
      ]
    }
    actions: [
      {
        actionGroupId: actionGroup.id
      }
    ]
  }
}

resource apiRestartsAlert 'Microsoft.Insights/metricAlerts@2026-01-01' = {
  name: 'gs-api-restarts'
  location: 'global'
  properties: {
    description: 'Fires when the GoodSort API restarts more than 2 times in 15 minutes.'
    severity: 2
    enabled: true
    scopes: [
      containerAppId
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          criterionType: 'StaticThresholdCriterion'
          name: 'cond0'
          metricName: 'RestartCount'
          operator: 'GreaterThan'
          threshold: 2
          timeAggregation: 'Total'
        }
      ]
    }
    actions: [
      {
        actionGroupId: actionGroup.id
      }
    ]
  }
}

resource otpEmailDownAlert 'Microsoft.Insights/scheduledQueryRules@2026-03-01' = {
  name: 'gs-otp-email-down'
  location: location
  properties: {
    description: 'Fires when OTP email delivery logs DomainNotLinked or send failures in the last 15 minutes.'
    severity: 1
    enabled: true
    scopes: [
      logAnalyticsWorkspaceId
    ]
    evaluationFrequency: 'PT15M'
    windowSize: 'PT15M'
    criteria: {
      allOf: [
        {
          query: 'ContainerAppConsoleLogs_CL | where Log_s has_any (\'DomainNotLinked\',\'OTP EMAIL IS DOWN\',\'Failed to send OTP email\')'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: [
        actionGroup.id
      ]
    }
  }
}

output actionGroupId string = actionGroup.id
