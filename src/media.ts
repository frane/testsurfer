/**
 * Media features for page.emulateMedia and the context options of the
 * same names. vibesurfer applies them (`vs_emulate`): matchMedia and
 * the page's @media rules follow, cross-origin sheets included.
 */

export interface MediaOptions {
  media?: 'screen' | 'print' | null;
  colorScheme?: 'light' | 'dark' | 'no-preference' | null;
  reducedMotion?: 'reduce' | 'no-preference' | null;
  forcedColors?: 'active' | 'none' | null;
  contrast?: 'more' | 'no-preference' | null;
}
