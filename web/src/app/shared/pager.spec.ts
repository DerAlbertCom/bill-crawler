import { TestBed } from '@angular/core/testing';
import { Pager } from './pager';

function render(page: number, total: number, pageSize = 50) {
  const fixture = TestBed.createComponent(Pager);
  fixture.componentRef.setInput('page', page);
  fixture.componentRef.setInput('pageSize', pageSize);
  fixture.componentRef.setInput('total', total);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

describe('Pager', () => {
  it('shows the range and the pages around the current one, with gaps', () => {
    const el = render(6, 1000);
    expect(el.textContent).toContain('251–300 of 1000');
    const numbers = Array.from(el.querySelectorAll('button')).map((b) => b.textContent!.trim());
    expect(numbers).toEqual(['‹ Previous', '1', '4', '5', '6', '7', '8', '20', 'Next ›']);
    expect(el.querySelectorAll('span.muted')[1]?.textContent).toBe('…');
  });

  it('has no buttons for a single page', () => {
    const el = render(1, 12);
    expect(el.textContent).toContain('1–12 of 12');
    expect(el.querySelectorAll('button').length).toBe(0);
  });
});
