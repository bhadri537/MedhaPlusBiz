export interface Paged<T> {
  items: T[]
  total: number
  page: number
  pageSize: number
}

export interface User {
  id: string
  email: string
  displayName: string
  role: 'Admin' | 'Operator' | 'Viewer'
  isActive: boolean
  createdAt: string
}

export interface Contact {
  id: string
  name: string
  phone: string
  email?: string | null
  city?: string | null
  attributes: Record<string, string>
  tags: string[]
  consentGiven: boolean
  consentSource?: string | null
  consentAt?: string | null
  optedOutAt?: string | null
  createdAt: string
  updatedAt: string
  groupIds: string[]
}

export type GroupType = 'AppManaged' | 'WhatsAppGroup'

export interface Group {
  id: string
  name: string
  description?: string | null
  type: GroupType
  externalGroupId?: string | null
  inviteLink?: string | null
  joinApprovalRequired: boolean
  memberCount: number
  createdAt: string
}

export interface GroupMember {
  contactId: string
  name: string
  phone: string
  city?: string | null
  consentGiven: boolean
  optedOutAt?: string | null
  inviteStatus: 'None' | 'Invited' | 'Joined' | 'Declined'
  addedAt: string
}

export interface Template {
  id: string
  name: string
  body: string
  category?: string | null
  mediaUrl?: string | null
  mediaType?: string | null
  providerTemplateName?: string | null
  language: string
  providerTemplateParams: string[]
  variables: string[]
  createdAt: string
  updatedAt: string
}

export type MessageStatus =
  | 'Pending' | 'Queued' | 'Sending' | 'Sent' | 'Delivered' | 'Read' | 'Failed' | 'Skipped' | 'AwaitingManualSend' | 'Cancelled'

export interface CampaignStats {
  total: number
  pending: number
  queued: number
  sent: number
  delivered: number
  read: number
  failed: number
  skipped: number
  awaitingManual: number
  cancelled: number
}

export interface Campaign {
  id: string
  name: string
  body: string
  templateId?: string | null
  mediaUrl?: string | null
  mediaType?: string | null
  provider: string
  status: 'Draft' | 'Approved' | 'Running' | 'Completed' | 'Cancelled'
  batchSize: number
  batchDelaySeconds: number
  scheduledAt?: string | null
  groupIds: string[]
  createdBy?: string | null
  approvedBy?: string | null
  createdAt: string
  approvedAt?: string | null
  completedAt?: string | null
  stats?: CampaignStats | null
}

export interface Message {
  id: string
  campaignId?: string | null
  contactId?: string | null
  groupId?: string | null
  recipientName: string
  recipient: string
  body: string
  mediaUrl?: string | null
  mediaType?: string | null
  provider: string
  status: MessageStatus
  statusReason?: string | null
  providerMessageId?: string | null
  deepLink?: string | null
  attempts: number
  nextAttemptAt?: string | null
  source: string
  createdAt: string
  sentAt?: string | null
  deliveredAt?: string | null
  readAt?: string | null
  failedAt?: string | null
}

export interface Inbound {
  id: string
  from: string
  fromName?: string | null
  contactId?: string | null
  body?: string | null
  messageType: string
  provider: string
  receivedAt: string
}

export interface Channel {
  id: string
  name: string
  description?: string | null
  url?: string | null
  isMonitored: boolean
  createdAt: string
  lastImportedAt?: string | null
  messageCount: number
}

export interface ChannelMessage {
  id: string
  channelId: string
  channel: string
  postedAt: string
  author?: string | null
  text: string
  links: string[]
  images: string[]
  attachments: string[]
  category: string
  source: string
}

export interface ChannelStat {
  channelId: string
  channel: string
  messages: number
  withLinks: number
  withMedia: number
  firstMessage?: string | null
  lastMessage?: string | null
  categories: Record<string, number>
}

export interface Dashboard {
  contacts: number
  optedOut: number
  groups: number
  templates: number
  channels: number
  channelMessages: number
  inboundMessages: number
  messagesByStatus: Record<MessageStatus, number>
  daily: { day: string; sent: number; delivered: number; read: number; failed: number }[]
  recentCampaigns: { id: string; name: string; status: string; createdAt: string; total: number; sent: number; delivered: number; read: number; failed: number; skipped: number }[]
  channelStats: ChannelStat[]
  apiUsage: { day: string; caller: string; count: number }[]
}

export interface Provider {
  name: string
  displayName: string
  isConfigured: boolean
  isDefault: boolean
  capabilities: {
    automatedSending: boolean
    media: boolean
    deliveryReceipts: boolean
    incomingMessages: boolean
    officialGroups: boolean
    requiresMetaAccess: boolean
  }
}

export interface ApiKey {
  id: string
  name: string
  prefix: string
  role: string
  createdAt: string
  lastUsedAt?: string | null
  revokedAt?: string | null
  usageCount: number
}

export interface Webhook {
  id: string
  url: string
  events: string[]
  active: boolean
  createdAt: string
}

export interface WebhookDelivery {
  id: string
  subscriptionId: string
  event: string
  status: string
  attempts: number
  lastStatusCode?: number | null
  lastError?: string | null
  createdAt: string
  deliveredAt?: string | null
}

export interface ExportSchedule {
  id: string
  name: string
  dataset: string
  format: string
  channelId?: string | null
  keyword?: string | null
  category?: string | null
  intervalHours: number
  enabled: boolean
  lastRunAt?: string | null
  nextRunAt: string
  lastFile?: string | null
}

export interface ImportResult {
  created: number
  updated: number
  skipped: number
  errors: string[]
}
