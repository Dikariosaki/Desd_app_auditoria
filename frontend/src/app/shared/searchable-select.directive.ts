import { DOCUMENT } from '@angular/common';
import { DestroyRef, Directive, inject } from '@angular/core';
import { MatSelect } from '@angular/material/select';
import type { MatOption } from '@angular/material/core';

/**
 * Adds a search box at the top of a `mat-select` panel so long option lists can
 * be filtered by typing. The select markup and its selected value stay intact.
 *
 * Usage: `<mat-select appSearchableSelect ...>`.
 */
@Directive({
  selector: 'mat-select[appSearchableSelect]',
  standalone: true,
})
export class SearchableSelectDirective {
  private readonly select = inject(MatSelect);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private searchBar: HTMLElement | null = null;
  private searchInput: HTMLInputElement | null = null;
  private emptyMessage: HTMLElement | null = null;
  private attachTimer?: ReturnType<typeof setTimeout>;

  private readonly openedSubscription = this.select.openedChange.subscribe(open => {
    this.cancelAttach();
    if (open) {
      // The overlay panel may not be rendered yet when `openedChange` fires.
      this.attachTimer = setTimeout(() => this.attach(), 0);
    } else {
      this.detach();
    }
  });

  constructor() {
    this.destroyRef.onDestroy(() => {
      this.cancelAttach();
      this.openedSubscription.unsubscribe();
      this.detach();
    });
  }

  private attach(): void {
    const panel = this.select.panel?.nativeElement as HTMLElement | undefined;
    if (!panel || this.searchBar) return;

    const bar = this.document.createElement('div');
    bar.className = 'select-search-bar';

    const input = this.document.createElement('input');
    input.type = 'search';
    input.className = 'select-search-input';
    input.placeholder = 'Buscar…';
    input.setAttribute('aria-label', 'Filtrar opciones');
    input.addEventListener('input', this.filterOptions);
    input.addEventListener('keydown', this.handleSearchKeydown);

    const empty = this.document.createElement('p');
    empty.className = 'select-search-empty';
    empty.textContent = 'Sin resultados';
    empty.hidden = true;

    bar.append(input, empty);
    panel.insertBefore(bar, panel.firstChild);

    this.searchBar = bar;
    this.searchInput = input;
    this.emptyMessage = empty;
    requestAnimationFrame(() => input.focus({ preventScroll: true }));
  }

  private detach(): void {
    for (const option of this.select.options) option._getHostElement().style.display = '';
    this.searchInput?.removeEventListener('input', this.filterOptions);
    this.searchInput?.removeEventListener('keydown', this.handleSearchKeydown);
    this.searchBar?.remove();
    this.searchBar = null;
    this.searchInput = null;
    this.emptyMessage = null;
  }

  private cancelAttach(): void {
    if (this.attachTimer !== undefined) {
      clearTimeout(this.attachTimer);
      this.attachTimer = undefined;
    }
  }

  private readonly filterOptions = (): void => {
    const term = (this.searchInput?.value ?? '').trim().toLocaleLowerCase();
    let visible = 0;
    for (const option of this.select.options) {
      const matches = !term || option.viewValue.toLocaleLowerCase().includes(term);
      option._getHostElement().style.display = matches ? '' : 'none';
      if (matches) visible++;
    }
    if (this.emptyMessage) this.emptyMessage.hidden = visible > 0;
  };

  private readonly handleSearchKeydown = (event: KeyboardEvent): void => {
    // Keep the select from treating our search input as its own type-ahead.
    event.stopPropagation();
    if (event.key === 'Escape') {
      event.preventDefault();
      this.select.close();
      return;
    }
    if (event.key === 'Enter') {
      event.preventDefault();
      this.visibleOptions()[0]?._selectViaInteraction();
      return;
    }
    if (event.key === 'ArrowDown') {
      event.preventDefault();
      this.visibleOptions()[0]?._getHostElement().focus();
    }
  };

  private visibleOptions(): MatOption[] {
    return this.select.options.filter(option => option._getHostElement().style.display !== 'none');
  }
}
