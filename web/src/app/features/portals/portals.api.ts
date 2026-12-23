import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { PortalInfo, PortalJob } from '../../shared/models';

@Injectable({ providedIn: 'root' })
export class PortalsApi {
  private readonly http = inject(HttpClient);

  list() {
    return this.http.get<PortalInfo[]>('/api/portals');
  }

  /** Starts a background run. `loginOnly`: log in and keep the session. Otherwise also download invoices from `since` (ISO instant). 409 while one runs. */
  start(name: string, loginOnly: boolean, since: string | null = null) {
    return this.http.post<PortalJob>(`/api/portals/${encodeURIComponent(name)}/job`, { loginOnly, since });
  }

  job(name: string) {
    return this.http.get<PortalJob | null>(`/api/portals/${encodeURIComponent(name)}/job`);
  }

  submitCode(name: string, code: string) {
    return this.http.post<PortalJob>(`/api/portals/${encodeURIComponent(name)}/job/code`, { code });
  }

  cancel(name: string) {
    return this.http.post<PortalJob | null>(`/api/portals/${encodeURIComponent(name)}/job/cancel`, {});
  }
}
