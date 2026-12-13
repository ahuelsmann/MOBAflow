import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import { afterEach } from 'vitest';

// App loads the page modules with a dynamic import; on a cold cache or under parallel runs that takes longer than 1 s.
configure({ asyncUtilTimeout: 20_000 });

afterEach(() => {
  cleanup();
});
