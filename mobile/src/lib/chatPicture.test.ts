import { chatPictureProblem, CHAT_PICTURE_MAX_BYTES } from './chatPicture';

describe('chatPictureProblem: what the support chat takes from the gallery', () => {
  it('takes a JPEG, PNG or WebP of up to 5 MB', () => {
    for (const name of ['picture.jpg', 'picture.jpeg', 'picture.PNG', 'picture.webp']) {
      expect(chatPictureProblem(name, 1000)).toBeNull();
    }
    expect(chatPictureProblem('picture.jpg', CHAT_PICTURE_MAX_BYTES)).toBeNull();
  });

  it('refuses any other kind of file, whatever it holds', () => {
    for (const name of ['picture.heic', 'picture.gif', 'picture.svg', 'picture.html', 'picture', 'picture.jpg.exe']) {
      expect(chatPictureProblem(name, 1000)).toMatch(/JPEG, PNG or WebP/);
    }
  });

  it('refuses a picture over 5 MB', () => {
    expect(chatPictureProblem('picture.jpg', CHAT_PICTURE_MAX_BYTES + 1)).toMatch(/over 5 MB/);
  });
});
