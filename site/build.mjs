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
  'icon-192.png', 'icon-512.png', 'og-image.png'
];
await mkdir(output, { recursive: true });
// Fail if a previous build contains unexpected files rather than publish them accidentally.
const unexpected = (await readdir(output)).filter((name) => !publicFiles.includes(name));
if (unexpected.length) throw new Error(`Unexpected files in site/dist: ${unexpected.join(', ')}`);
for (const name of publicFiles) await copyFile(join(here, name), join(output, name));
console.log(`Ready: ${publicFiles.length} public assets in site/dist`);
