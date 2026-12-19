import { expect, type Locator } from '@playwright/test';

/** Checks a rendered dark control against the closest painted surface and keeps the measured ratio. */
export const textContrast = async (control: Locator): Promise<number> => {
  await expect(control).toBeVisible();
  return control.evaluate(element => {
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = 1;
    const context = canvas.getContext('2d')!;
    const rgba = (color: string) => {
      context.clearRect(0, 0, 1, 1);
      context.fillStyle = color;
      context.fillRect(0, 0, 1, 1);
      return [...context.getImageData(0, 0, 1, 1).data];
    };
    const luminance = (rgb: number[]) => rgb.slice(0, 3).reduce((total, channel, index) => {
      const value = channel / 255;
      return total + [0.2126, 0.7152, 0.0722][index] * (value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4);
    }, 0);
    const foreground = rgba(getComputedStyle(element).color);
    const layers = [];
    for (let node: Element | null = element; node; node = node.parentElement) {
      const paint = rgba(getComputedStyle(node).backgroundColor);
      layers.push(paint);
      if (paint[3] === 255) break;
    }
    const background = layers.reverse().reduce((under, paint) =>
      under.map((value, index) => value * (1 - paint[3] / 255) + paint[index] * paint[3] / 255), [255, 255, 255]);
    const ink = luminance(foreground), surface = luminance(background);
    return (Math.max(ink, surface) + 0.05) / (Math.min(ink, surface) + 0.05);
  });
};
