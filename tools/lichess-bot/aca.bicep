@description('Azure region for all resources.')
param location string = resourceGroup().location

@description('Name of the existing Azure Container Registry (must have admin user enabled).')
param acrName string

@description('Name of the Azure Container Apps Managed Environment (Workload Profiles mode).')
param environmentName string = 'lichess-bot-env'

@description('Name of the Log Analytics workspace used by the Container Apps environment.')
param logAnalyticsName string = 'lichess-bot-logs'

@description('List of bot definitions: [{ name, imageTag, cpu, memory }].')
param bots array

@secure()
@description('Map of bot name to Lichess bot API token.')
param botTokens object

resource acr 'Microsoft.ContainerRegistry/registries@2023-07-01' existing = {
  name: acrName
}

resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource managedEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: environmentName
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logAnalytics.properties.customerId
        sharedKey: logAnalytics.listKeys().primarySharedKey
      }
    }
    workloadProfiles: [
      {
        name: 'Consumption'
        workloadProfileType: 'Consumption'
      }
    ]
  }
}

resource containerApps 'Microsoft.App/containerApps@2024-03-01' = [for bot in bots: {
  name: bot.name
  location: location
  properties: {
    managedEnvironmentId: managedEnv.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      secrets: [
        {
          name: 'acr-password'
          value: acr.listCredentials().passwords[0].value
        }
        {
          name: 'lichess-bot-token'
          #disable-next-line use-secure-value-for-secure-inputs
          value: botTokens[bot.name]
        }
      ]
      registries: [
        {
          server: acr.properties.loginServer
          username: acr.listCredentials().username
          passwordSecretRef: 'acr-password'
        }
      ]
    }
    template: {
      containers: [
        {
          name: bot.name
          image: '${acr.properties.loginServer}/${bot.imageTag}'
          resources: {
            cpu: json(bot.cpu)
            memory: bot.memory
          }
          env: [
            {
              name: 'LICHESS_BOT_TOKEN'
              secretRef: 'lichess-bot-token'
            }
          ]
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 1
      }
    }
  }
}]

output environmentId string = managedEnv.id
output containerAppNames array = [for (bot, i) in bots: containerApps[i].name]
