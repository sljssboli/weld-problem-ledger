export type Line = { id: string; code: string; name: string; sortOrder: number; active: boolean };
export type Station = { id: string; lineId: string; code: string; name: string; sortOrder: number; active: boolean };
export type Shift = { id: string; code: string; name: string; sortOrder: number; active: boolean };
export type OwnershipOption = { id: string; code: string; name: string; sortOrder: number; active: boolean };
export type ShiftSegment = { shiftId: string; startMinute: number; endMinute: number; wraps: boolean };
export type ShiftRuleSet = { id: string; name: string; effectiveFrom: string; effectiveTo: string | null; segments: ShiftSegment[] };

export type Photo = {
  id: string;
  recordId: string;
  sha256: string;
  sizeBytes: number;
  width: number;
  height: number;
  capturedAt: string | null;
  source: string;
  uploadedAt: string | null;
  sortOrder: number;
  deletedAt: string | null;
  deletedBy: string | null;
  deleteReason: string | null;
};

export type RecordRow = {
  id: string;
  businessDate: string | null;
  shiftId: string | null;
  shiftName: string | null;
  shiftRuleSetId: string | null;
  lineId: string;
  stationId: string;
  lineNameSnapshot: string | null;
  stationNameSnapshot: string | null;
  lineName: string | null;
  stationName: string | null;
  ownershipId: string;
  ownershipName: string | null;
  problem: string;
  analysis: string;
  resolution: string;
  occurredStart: string;
  occurredEnd: string | null;
  status: 'open' | 'closed';
  operatorLabel: string | null;
  deviceId: string | null;
  deviceName: string | null;
  source: string;
  version: number;
  classificationOverridden: boolean;
  overrideReason: string | null;
  createdAtClient: string | null;
  createdAtServer: string;
  updatedAtServer: string;
  deletedAt: string | null;
  deletedBy: string | null;
  deleteReason: string | null;
  aiAssisted: boolean;
  photoCount: number;
  photos: Photo[] | null;
};

export type RecordList = { total: number; page: number; page_size: number; items: RecordRow[] };

export type Device = {
  id: string;
  name: string;
  platform: string;
  app_version: string | null;
  paired_at: string;
  last_seen_at: string | null;
  last_ip: string | null;
  revoked_at: string | null;
  upload_count: number;
  status: string;
};

export type ProbeInfo = {
  status: string;
  version: string;
  server_id: string;
  server_name: string;
  lan_ips: string[];
  lan_port: number;
  local_port: number;
  uptime_seconds: number;
  data_dir: string;
  data_dir_source: string;
  data_dir_changeable: boolean;
  disk_free_bytes: number;
  disk_warn: boolean;
  lan_firewall_allowed: boolean;
  lan_firewall_detail: string;
  lan_firewall_profiles: string;
  total_records: number;
  today_records: number;
  last_upload_at: string | null;
  last_record_update: string | null;
  cert_fingerprint_short: string;
  devices: Device[];
  server_time: string;
};

export type MasterData = {
  config_version: number;
  lines: Line[];
  stations: Station[];
  shifts: Shift[];
  ownership_options: OwnershipOption[];
  shift_rule_sets: ShiftRuleSet[];
};

export type AiProvider = {
  id: string;
  display_name: string;
  base_url: string;
  api_key_masked: string;
  has_api_key: boolean;
  model: string;
  timeout_seconds: number;
  max_tokens: number;
  enabled: boolean;
  created_at: string;
  updated_at: string;
};

export type AiRun = {
  id: string;
  provider: string;
  model: string;
  taskType: string;
  recordIds: string;
  status: string;
  tokenUsage: string | null;
  responseText: string | null;
  errorMessage: string | null;
  createdBy: string;
  createdAt: string;
  finishedAt: string | null;
};

export type AuditItem = {
  id: number;
  actorType: string;
  actorId: string | null;
  action: string;
  entityType: string;
  entityId: string | null;
  beforeJson: string | null;
  afterJson: string | null;
  reason: string | null;
  createdAt: string;
};

export type RecordFilter = {
  date_from?: string;
  date_to?: string;
  shift_id?: string;
  line_id?: string;
  station_id?: string;
  station?: string;
  status?: string;
  keyword?: string;
  include_deleted?: boolean;
  page?: number;
  page_size?: number;
  sort_by?: string;
  sort_dir?: string;
};

export type UpdateStatus = {
  current_version: string;
  latest_version: string | null;
  has_update: boolean;
  release_name: string | null;
  release_notes: string | null;
  published_at: string | null;
  release_url: string | null;
  download_url: string | null;
  windows_download_url: string | null;
  android_download_url: string | null;
  checked_at: string | null;
  error: string | null;
  enabled: boolean;
  repo: string;
};
