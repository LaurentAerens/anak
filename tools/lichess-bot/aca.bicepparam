using './aca.bicep' with {
  mode: 'stack'
  name: 'lichess-bots-stack'
  scope: '/subscriptions/06fdd65f-f988-40d4-9c25-500beb143536/resourceGroups/rg-bicepbrainbite-10-6'
  actionOnUnmanage: {
    resources: 'delete'
  }
  denySettings: {
    mode: 'none'
  }
}

param location = 'westeurope'
param acrName = 'zanakbotacrla01'
param environmentName = 'lichess-bot-env'
param logAnalyticsName = 'lichess-bot-logs'

param bots = [
  {
    name: 'zanak-lichess-bot'
    imageTag: 'zanak-lichess-bot:latest'
    cpu: '2.0'
    memory: '4Gi'
  }
  {
    name: 'anak-lichess-bot'
    imageTag: 'anak-lichess-bot:latest'
    cpu: '2.0'
    memory: '4Gi'
  }
]

param botTokens = {
  'zanak-lichess-bot': externalInput('sys.envVar', 'ZANAK_LICHESS_TOKEN')
  'anak-lichess-bot': externalInput('sys.envVar', 'ANAK_LICHESS_TOKEN')
}
