export const maximumPhotoInput = 20_000_000;

export async function preparePhoto(file: File): Promise<Blob> {
  const picture = await createImageBitmap(file);
  try {
    const canvas = document.createElement('canvas');
    const scale = Math.min(1, 1600 / Math.max(picture.width, picture.height));
    canvas.width = Math.max(1, Math.round(picture.width * scale));
    canvas.height = Math.max(1, Math.round(picture.height * scale));
    const context = canvas.getContext('2d');
    if (!context) throw new Error('Photo preparation is unavailable.');
    context.fillStyle = '#ffffff';
    context.fillRect(0, 0, canvas.width, canvas.height);
    context.drawImage(picture, 0, 0, canvas.width, canvas.height);
    for (const quality of [0.85, 0.68, 0.50, 0.32]) {
      const data = await new Promise<Blob | null>(done => canvas.toBlob(done, 'image/jpeg', quality));
      if (data && data.size > 0 && data.size <= 1_000_000) return data;
    }
    throw new Error('Choose a smaller photo.');
  } finally { picture.close(); }
}
