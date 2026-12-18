export type Role = 'Landlord' | 'Tenant'
export interface Profile {
  id: string
  role: Role
  email: string
  name: string
  surname: string
  patronymic?: string
  phoneNumber?: string
  avatar?: string
}

export interface Session { accessToken: string; expiresIn: number; user: Profile }

export interface Address {
  town: string
  street: string
  houseNumber: string
  building?: string
  apartment?: string
  floor?: string
  entrance?: string
}

export interface Facility {
  id: string
  typeId: number
  name: string
  price: number
  description?: string
  contactPhone?: string
  address: Address
  status: 'Free' | 'Rented' | 'Archived'
  version: number
  awaitingMoveIn: boolean
  underRepair: boolean
  coverPhotoId?: string
}

export interface RentalTerms {
  startDate: string
  endDate: string
  monthlyPrice: number
  paymentDay: number
  depositAmount?: number | null
  depositReturnTerms?: string
  utilitiesTerms?: string
  additionalTerms?: string
}

export interface Rental extends RentalTerms {
  id: string
  facilityId: string
  ownerId: string
  renterId?: string
  facilityName: string
  status: 'Draft' | 'Invited' | 'Scheduled' | 'Active' | 'Completed' | 'Cancelled'
  version: number
  snapshot?: Facility
  writable?: boolean | null
}

export interface Proposal {
  id: string
  type: 'TermsChange' | 'Extend' | 'TerminateRequest'
  status: 'Pending' | 'Accepted' | 'Rejected'
  baseVersion: number
  createdBy: string
  terms?: RentalTerms
}

export interface Charge {
  id: string
  rentalId: string
  dueDate: string
  billingMonth: string
  amount: number
  status: 'Pending' | 'AwaitingConfirmation' | 'Paid'
}

export interface Attachment {
  id: string
  originalFileName: string
  contentType: string
  size: number
  category?: string
}

export interface RepairRequest {
  id: string
  name: string
  description: string
  facilityId: string
  rentalId: string
  createdBy: string
  categoryId: number
  priority: string
  status: string
  version: number
  createdAt: string
  rejectionReason?: string
}

export interface NotificationItem {
  id: string
  title: string
  type: string
  targetType: string
  targetId?: string
  rentalId?: string
  createdAt: string
  readAt?: string
}


