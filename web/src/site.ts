// The public address of the site. Canonical links, the sitemap and OpenGraph URLs always use it, whatever origin the request came from.
export const SITE_ORIGIN = "https://10000hours.meme";

export const absoluteUrl = (path: string): string => `${SITE_ORIGIN}${path}`;
