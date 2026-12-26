#!/usr/bin/env node
// Copy only public product-site assets. Keep checks, configuration and credentials out of Pages.
import { copyFile, mkdir, readdir } from 'node:fs/promises';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const output = join(here, 'dist');
const publicFiles = [
  'index.html', 'site.css', 'app.js', 'i18n.js', 'site.webmanifest',
  'favicon.ico', 'favicon-32.png', 'favicon-16.png', 'apple-touch-icon.png',
  'icon-192.png', 'icon-512.png', 'og-image.png',
  '_headers', '_redirects', 'update-manifest.json', 'release/index.html',
  'auth.js', 'login/index.html', 'login/login.js', 'login/login.css',
  'docs/index.html', 'docs/docs.css', 'docs/guide.html', 'docs/privacy.html',
  'docs/account-sync.html', 'docs/updates.html', 'docs/platforms.html'
];
await mkdir(output, { recursive: true });
// Fail if a previous build contains unexpected files rather than publish them accidentally.
// Nested public paths (release/index.html) are allowed through their top-level directory.
const allowedTop = new Set(publicFiles.map((name) => name.split('/')[0]));
const unexpected = (await readdir(output)).filter((name) => !allowedTop.has(name));
if (unexpected.length) throw new Error(`Unexpected files in site/dist: ${unexpected.join(', ')}`);
for (const name of publicFiles) {
  const destination = join(output, name);
  await mkdir(dirname(destination), { recursive: true });
  await copyFile(join(here, name), destination);
}
console.log(`Ready: ${publicFiles.length} public assets in site/dist`);
