import { test, expect } from '@playwright/test';

test('adds todos', async ({ page }) => {
  await page.goto('/');
  await page.getByLabel('New todo').fill('Buy milk');
  await page.getByRole('button', { name: 'Add' }).click();
  await page.getByLabel('New todo').fill('Walk the dog');
  await page.getByRole('button', { name: 'Add' }).click();
  await expect(page.getByRole('listitem')).toHaveCount(2);
  await expect(page.getByText('2 items left')).toBeVisible();
});

test('completes and clears a todo', async ({ page }) => {
  await page.goto('/');
  await page.getByLabel('New todo').fill('Buy milk');
  await page.getByRole('button', { name: 'Add' }).click();
  await page.getByRole('checkbox', { name: 'Mark Buy milk done' }).click();
  await page.getByRole('button', { name: 'Clear completed' }).click();
  await expect(page.getByRole('listitem')).toHaveCount(0);
});

test('deletes a todo', async ({ page }) => {
  await page.goto('/');
  await page.getByLabel('New todo').fill('Buy milk');
  await page.getByRole('button', { name: 'Add' }).click();
  await page.getByRole('button', { name: 'Delete Buy milk' }).click();
  await expect(page.getByText('All clear. Add your first todo.')).toBeVisible();
});
