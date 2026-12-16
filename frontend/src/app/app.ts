import { CommonModule } from '@angular/common';
import { Component, ElementRef, computed, ViewChild, effect, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';
import { AuthService } from './core/auth.service';
import { ToastContainerComponent } from './shared/toast-container.component';

@Component({
  selector: 'app-root',
  imports: [CommonModule, RouterLink, RouterLinkActive, RouterOutlet, ToastContainerComponent],
  templateUrl: './app.html',
})
export class App {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  @ViewChild('mobileNavigation') private mobileNavigation?: ElementRef<HTMLDialogElement>;
  readonly user = this.auth.user;
  readonly empresa = this.auth.empresa;
  readonly companyAdministration = this.auth.companyAdministration;
  readonly isAdmin = this.auth.isAdmin;
  readonly isSuperAdmin = this.auth.isSuperAdmin;
  readonly isGlobalAdmin = this.auth.isGlobalAdmin;
  readonly isQualityCoordinator = this.auth.isQualityCoordinator;
  readonly isQualityUser = this.auth.isQualityUser;
  readonly canImport = this.auth.canImport;
  /** Role of the signed-in account, explicit so nobody has to infer it from the menu. */
  readonly role = computed<{ key: string; label: string; hint: string }>(() => {
    if (this.isSuperAdmin()) return { key: 'admin', label: 'Administrador', hint: 'Gestiona productos, usuarios y asigna cajas a líderes operativos.' };
    if (this.isQualityCoordinator() || this.isAdmin()) return { key: 'coordinator', label: 'Líder operativo', hint: 'Reparte a digitalizadores las cajas que le asignó el administrador.' };
    return { key: 'quality', label: 'Digitalizador', hint: 'Procesa las cajas que le asignó su líder operativo.' };
  });
  readonly sidebarCollapsed = signal(false);
  readonly mobileNavigationOpen = signal(false);
  private readonly navigated = this.router.events.pipe(filter(event => event instanceof NavigationEnd));
  readonly sectionTitle = toSignal(this.navigated.pipe(map(() => this.route.firstChild?.snapshot.title)), {
    initialValue: this.route.snapshot.firstChild?.title,
  });
  readonly customHeading = toSignal(this.navigated.pipe(map(() => this.route.firstChild?.snapshot.data['customHeading'] === true)));
  private readonly focusRoute = toSignal(this.navigated.pipe(map(() => this.route.firstChild?.snapshot.data['focusLayout'] === true)));
  /** Sidebar-less layout for the global admin landing; a super admin inside a company keeps the menu. */
  readonly focusLayout = computed(() => !!this.focusRoute() && this.isGlobalAdmin());

  constructor() {
    this.navigated.pipe(takeUntilDestroyed()).subscribe(() => this.closeMobileNavigation());
    let signedIn = !!this.user();
    effect(() => {
      const hasUser = !!this.user();
      if (signedIn && !hasUser) {
        void this.router.navigate(['/acceso'], {
          replaceUrl: true,
          queryParams: this.auth.expired() ? { volver: this.router.url } : {},
        });
      }
      signedIn = hasUser;
    });
  }

  toggleSidebar(): void { this.sidebarCollapsed.update(collapsed => !collapsed); }

  openMobileNavigation(): void {
    const dialog = this.mobileNavigation?.nativeElement;
    if (!dialog || dialog.open) return;
    dialog.showModal();
    this.mobileNavigationOpen.set(true);
  }

  closeMobileNavigation(): void {
    const dialog = this.mobileNavigation?.nativeElement;
    if (dialog?.open) dialog.close();
    this.mobileNavigationOpen.set(false);
  }

  dismissMobileNavigation(event: MouseEvent): void {
    if (event.target === event.currentTarget) this.closeMobileNavigation();
  }

  logout(): void { this.auth.logout(); }
}
