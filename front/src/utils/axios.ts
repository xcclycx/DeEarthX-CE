import axios, { AxiosInstance, AxiosResponse } from 'axios';
import { API_BASE } from './api';

const axiosInstance: AxiosInstance = axios.create({
  // 统一从 VITE_API_HOST/VITE_API_PORT 派生，避免改端口时此处失配（OBS1）。
  baseURL: API_BASE,
  timeout: 10000,
  headers: {
    'Content-Type': 'application/json'
  }
});

axiosInstance.interceptors.request.use(
  (config) => {
    return config;
  },
  (error) => {
    return Promise.reject(error);
  }
);

axiosInstance.interceptors.response.use(
  (response: AxiosResponse) => {
    return response;
  },
  (error) => {
    console.error('Axios error:', error);
    return Promise.reject(error);
  }
);

export default axiosInstance;
