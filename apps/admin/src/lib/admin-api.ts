import "server-only";
import { headers } from "next/headers";
import { redirect } from "next/navigation";
import type {
  AdminApi,
  AuditEntry,
  DashboardData,
  EventSummary,
  JobSummary,
  MarketMonitor,
  ResolutionCandidate,
  UserSummary,
} from "./admin-types";
import {
  auditRows,
  dashboardData,
  eventRows,
  jobRows,
  marketMonitor,
  resolutionRows,
  userRows,
} from "./mock-data";

class MockAdminApi implements AdminApi {
  async getDashboard(): Promise<DashboardData> {
    return dashboardData;
  }

  async getEvents(): Promise<EventSummary[]> {
    return eventRows;
  }

  async getMarket(id: string): Promise<MarketMonitor> {
    return { ...marketMonitor, market: { ...marketMonitor.market, id } };
  }

  async getResolutions(): Promise<ResolutionCandidate[]> {
    return resolutionRows;
  }

  async getUsers(): Promise<UserSummary[]> {
    return userRows;
  }

  async getJobs(): Promise<JobSummary[]> {
    return jobRows;
  }

  async getAudit(): Promise<AuditEntry[]> {
    return auditRows;
  }
}

class HttpAdminApi implements AdminApi {
  constructor(private readonly baseUrl: string) {}

  private async request<T>(path: string): Promise<T> {
    const incomingHeaders = await headers();
    const cookie = incomingHeaders.get("cookie");
    const response = await fetch(`${this.baseUrl}${path}`, {
      cache: "no-store",
      headers: {
        Accept: "application/json",
        ...(cookie ? { Cookie: cookie } : {}),
      },
    });

    if (response.status === 401 || response.status === 403) {
      redirect("/admin/login");
    }

    if (!response.ok) {
      throw new Error(`Admin API ${response.status}: ${path}`);
    }

    return response.json() as Promise<T>;
  }

  getDashboard() {
    return this.request<DashboardData>("/admin/dashboard");
  }

  getEvents() {
    return this.request<EventSummary[]>("/admin/events");
  }

  getMarket(id: string) {
    return this.request<MarketMonitor>(`/admin/markets/${encodeURIComponent(id)}/monitor`);
  }

  getResolutions() {
    return this.request<ResolutionCandidate[]>("/admin/resolutions/pending");
  }

  getUsers() {
    return this.request<UserSummary[]>("/admin/users");
  }

  getJobs() {
    return this.request<JobSummary[]>("/admin/jobs");
  }

  getAudit() {
    return this.request<AuditEntry[]>("/admin/audit");
  }
}

export const getAdminApi = (): AdminApi => {
  const baseUrl = process.env.ADMIN_API_URL;
  return baseUrl ? new HttpAdminApi(baseUrl.replace(/\/$/, "")) : new MockAdminApi();
};

export const isAdminApiConfigured = () => Boolean(process.env.ADMIN_API_URL);
