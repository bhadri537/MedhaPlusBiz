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
  state?: string | null
  pincode?: string | null
  address?: string | null
  schoolClass?: string | null
  degreeClass?: string | null
  subject?: string | null
  fatherName?: string | null
  dateOfBirth?: string | null
  gender?: string | null
  status: 'InReview' | 'Verified'
  verifiedAt?: string | null
  verifiedBy?: string | null
  phoneIssue?: string | null
  emailIssue?: string | null
  emailSuggestion?: string | null
  checkedAt?: string | null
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

export interface ContactFields {
  cities: string[]
  states: string[]
  subjects: string[]
  classes: string[]
  customFields: string[]
  inReview: number
  withIssues: number
}

export interface VerifyResult {
  verified: number
  failed: { id: string; name: string; reason: string }[]
}

export interface AutoGroupResult {
  groups: { name: string; description: string; channel: GroupChannel; category: GroupCategory; members: number; isNew: boolean }[]
  removed: string[]
  contacts: number
  mailContacts: number
  phoneContacts: number
  unassigned: number
}

export type GroupType = 'AppManaged' | 'WhatsAppGroup'
export type GroupChannel = 'Mail' | 'Phone'
export type GroupCategory = 'City' | 'SchoolClass' | 'Degree'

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
  isAutomatic: boolean
  /** Set on automatic groups only. */
  channel?: GroupChannel | null
  category?: GroupCategory | null
}

export interface GroupMember {
  contactId: string
  name: string
  phone: string
  email?: string | null
  hasValidEmail: boolean
  city?: string | null
  consentGiven: boolean
  optedOutAt?: string | null
  inviteStatus: 'None' | 'Invited' | 'Joined' | 'Declined'
  addedAt: string
}

export interface Template {
  id: string
  name: string
  channel: RecruitmentChannel
  subject?: string | null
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

/** People in To and Cc see each other's addresses; people in Bcc are hidden. */
export type MailField = 'To' | 'Cc' | 'Bcc'

export interface EmailStatus {
  isConfigured: boolean
  from?: string | null
  maxPerEmail: number
}

export interface Campaign {
  id: string
  name: string
  subject?: string | null
  body: string
  bodyHtml?: string | null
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
  mailField?: MailField | null
  mailBatch?: number | null
}

export type ForwardSource = 'Sent' | 'Received' | 'Channel'

/** An earlier WhatsApp message that can be sent again. */
export interface ForwardableMessage {
  id: string
  from: string
  date: string
  body: string
  mediaUrl?: string | null
  mediaType?: string | null
  /** Set when the message used a template approved by Meta. */
  templateId?: string | null
  /** Set when the text was written for one person. */
  personName?: string | null
  /** Kind of file that can't be sent again, because it is not stored. */
  missingMedia?: string | null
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
  unchanged?: number
  warnings?: string[]
  groups?: AutoGroupResult | null
}

export type RecruitmentChannel = 'Email' | 'WhatsApp'
export const RECRUITMENT_STATUSES = ['New', 'Contacted', 'Interested', 'Interviewing', 'Onboarded', 'NotInterested'] as const
export type RecruitmentStatus = (typeof RECRUITMENT_STATUSES)[number]
export type RecruitmentMessageStatus = 'Pending' | 'Sending' | 'LinkOpened' | 'Sent' | 'Failed' | 'Bounced' | 'Invalid' | 'Cancelled'

export interface RecruitmentContact {
  id: string
  name: string
  email?: string | null
  countryCode: string
  mobile?: string | null
  city?: string | null
  status: RecruitmentStatus
  isActive: boolean
  emailStatus?: 'Pending' | 'Sent' | 'Failed' | 'Invalid' | null
  whatsAppStatus?: 'Pending' | 'LinkOpened' | 'Sent' | 'Failed' | 'Invalid' | null
  emailIssue?: string | null
  emailSuggestion?: string | null
  phoneIssue?: string | null
  phoneSuggestion?: string | null
  lastEmailSentAt?: string | null
  lastWhatsAppSentAt?: string | null
  consentGiven: boolean
  consentSource?: string | null
  consentAt?: string | null
  optedOutAt?: string | null
}

export interface RecruitmentMessage {
  id: string
  runId: string
  contactId?: string | null
  contactName: string
  channel: RecruitmentChannel
  recipient: string
  subject?: string | null
  body: string
  status: RecruitmentMessageStatus
  error?: string | null
  batchNumber?: number | null
  attempts: number
  createdAt: string
  linkOpenedAt?: string | null
  sentAt?: string | null
  failedAt?: string | null
}

export interface WhatsAppQueue {
  runId: string
  createdAt: string
  createdBy: string
  batchSize: number
  batchDelayMinutes: number
  counts: { total: number; pending: number; linkOpened: number; sent: number; failed: number; invalid: number; cancelled: number }
  currentBatch?: number | null
  batchCount: number
  availableAt?: string | null
  current: RecruitmentMessage[]
  awaitingConfirmation: RecruitmentMessage[]
}

export interface RecruitmentSummary {
  contacts: number
  activeContacts: number
  optedOut: number
  withoutConsent: number
  emailsSent: number
  emailsFailed: number
  emailsWaiting: number
  whatsAppInitiated: number
  whatsAppConfirmed: number
  whatsAppFailed: number
  invalidEmails: number
  invalidMobiles: number
  pendingEmail: number
  pendingWhatsApp: number
  lastEmailSentAt?: string | null
  lastWhatsAppSentAt?: string | null
  lastWhatsAppOpenedAt?: string | null
  emailConfigured: boolean
  bounceWebhookConfigured: boolean
  whatsAppUsedToday: number
  whatsAppDailyLimit: number
}

export interface SkippedRecipient {
  contactId: string
  name: string
  reason: string
}

export interface ChannelPlan {
  ready: number
  skipped: SkippedRecipient[]
  missingVariables: string[]
  samples: { contactId: string; name: string; subject?: string | null; body: string }[]
}

export interface SendPlan {
  email?: ChannelPlan | null
  whatsApp?: ChannelPlan | null
  blocker?: string | null
}

export interface RecruitmentSettings {
  batchSize: number
  batchDelayMinutes: number
  dailyMessageLimit: number
  duplicateWindowDays: number
}

export interface RecruitmentAudit {
  id: number
  at: string
  actor: string
  action: string
  contactId?: string | null
  contactName?: string | null
  details?: string | null
}
